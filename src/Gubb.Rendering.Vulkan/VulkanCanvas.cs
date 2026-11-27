using Silk.NET.Vulkan;

namespace Gubb.Rendering.Vulkan;

internal sealed class VulkanCanvasRegistration(
    Action<VulkanCanvasResources> create,
    Action<VulkanCanvasDraw> draw,
    Action<VulkanCanvasRelease> release)
{
    private readonly object _gate = new();
    private Action? _imageReady;
    internal Action<VulkanCanvasResources> Create { get; } = create ?? throw new ArgumentNullException(nameof(create));
    internal Action<VulkanCanvasDraw> Draw { get; } = draw ?? throw new ArgumentNullException(nameof(draw));
    internal Action<VulkanCanvasRelease> Release { get; } = release ?? throw new ArgumentNullException(nameof(release));
    internal Action? ImageReady
    {
        get { lock (_gate) return _imageReady; }
        set
        {
            lock (_gate)
            {
                _imageReady = value;
            }
        }
    }

    internal Action? CaptureImageReady() { lock (_gate) return _imageReady; }
}

internal sealed record VulkanCanvasResources(Vk Api, PhysicalDevice PhysicalDevice, Device Device,
    RenderPass RenderPass, long Generation, Format ColourFormat, Extent2D PixelSize);
internal sealed record VulkanCanvasDraw(VulkanCanvasResources Resources, CommandBuffer CommandBuffer,
    CancellationToken CancellationToken);
internal enum VulkanCanvasReleaseReason { Retired, CreationFailed, DeviceLost }
internal sealed record VulkanCanvasRelease(VulkanCanvasResources Resources, VulkanCanvasReleaseReason Reason);
internal delegate Result VulkanCanvasSubmit(Queue queue, CommandBuffer commandBuffer, Fence fence);
internal readonly record struct VulkanCanvasImageLease(long Generation, int Slot, ImageView View,
    Extent2D PixelSize, long Reservation);

/// <summary>Owns a bounded offscreen producer on the renderer's graphics device.</summary>
internal sealed unsafe class VulkanCanvasWorker : IDisposable
{
    private const int SlotCount = 3;
    private const ulong PollNanoseconds = 1_000_000;
    private const int StopWaitMilliseconds = 2_000;
    private readonly object _gate = new();
    private readonly AutoResetEvent _wake = new(false);
    private int _wakeDisposed;
    private readonly Vk _vk;
    private readonly PhysicalDevice _physicalDevice;
    private readonly Device _device;
    private readonly Queue _graphicsQueue;
    private readonly uint _graphicsFamily;
    private readonly VulkanCanvasRegistration _registration;
    private readonly VulkanCanvasSubmit _submit;
    private readonly Thread _thread;
    private uint _requestedWidth, _requestedHeight;
    private long _requestToken;
    private bool _active, _stopRequested, _retirementAuthorized, _started, _retained, _faulted, _faultNotified;
    private Exception? _terminalError;
    private Generation? _generation;
    private long _nextGeneration, _nextReservation;
    private long _producerSubmissionCount, _producerFenceCompletionCount, _latestReadyReplacementCount;
    private int _maximumPendingProducerCount;
    private int _latestSlot = -1, _pinnedSlot = -1, _producerSlot = -1;
    private Task? _cancelCallbacks;
    private bool _cancellationStarted;

    internal Exception? TerminalError { get { lock (_gate) return _terminalError; } }
    internal bool IsRetained { get { lock (_gate) return _retained; } }

    internal VulkanCanvasWorker(Vk vk, PhysicalDevice physicalDevice, Device device, Queue graphicsQueue,
        uint graphicsFamily, VulkanCanvasRegistration registration, VulkanCanvasSubmit submit)
    {
        _vk = vk ?? throw new ArgumentNullException(nameof(vk));
        _physicalDevice = physicalDevice;
        _device = device;
        _graphicsQueue = graphicsQueue;
        _graphicsFamily = graphicsFamily;
        _registration = registration ?? throw new ArgumentNullException(nameof(registration));
        _submit = submit ?? throw new ArgumentNullException(nameof(submit));
        _thread = new Thread(Run) { IsBackground = true, Name = "Gubb Vulkan canvas" };
    }

    internal void Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_stopRequested, this);
            if (_started) throw new InvalidOperationException("The Vulkan canvas worker has already started.");
            _thread.Start();
            _started = true;
        }
    }

    internal void SetSize(uint width, uint height, bool active)
    {
        CancellationDispatch? cancellation = null;
        lock (_gate)
        {
            if (_stopRequested) return;
            bool nextActive = active && width != 0 && height != 0;
            if (_requestedWidth != width || _requestedHeight != height || _active != nextActive)
                _requestToken++;
            _requestedWidth = width;
            _requestedHeight = height;
            _active = nextActive;
            if (_generation?.DrawCancellation is not null
                && !_generation.RetirementClaimed
                && (_generation.RequestToken != _requestToken || !_active))
                cancellation = PrepareCancellationLocked(_generation.DrawCancellation);
            if (!_active)
            {
                if (_pinnedSlot >= 0 && _generation is not null)
                    _generation.Slots[_pinnedSlot].Pinned = false;
                _pinnedSlot = -1;
            }
        }
        if (cancellation is not null) DispatchCancellation(cancellation);
        SignalWorker();
    }

    internal bool TryReserveForRecording(out VulkanCanvasImageLease lease)
    {
        lock (_gate)
        {
            lease = default;
            Generation? generation = _generation;
            if (generation is null || !_active || _stopRequested || _faulted || _retained
                || generation.RequestToken != _requestToken
                || generation.Resources.PixelSize.Width != _requestedWidth
                || generation.Resources.PixelSize.Height != _requestedHeight) return false;
            int slotIndex = _latestSlot >= 0 ? _latestSlot : _pinnedSlot;
            if (slotIndex < 0) return false;
            Slot slot = generation.Slots[slotIndex];
            if (!slot.Ready || slot.Recording || slot.ProducerPending) return false;
            long reservation = ++_nextReservation;
            slot.Recording = true;
            slot.Reservation = reservation;
            lease = new(generation.Resources.Generation, slotIndex, slot.View, generation.Resources.PixelSize, reservation);
            return true;
        }
    }

    internal void CommitConsumer(VulkanCanvasImageLease lease)
    {
        lock (_gate)
        {
            Slot slot = GetReservedSlot(lease);
            slot.Recording = false;
            slot.ConsumerPending = true;
            if (_pinnedSlot >= 0 && _pinnedSlot != lease.Slot && _generation is not null)
                _generation.Slots[_pinnedSlot].Pinned = false;
            slot.Pinned = true;
            _pinnedSlot = lease.Slot;
        }
        SignalWorker();
    }

    internal void AbandonRecording(VulkanCanvasImageLease lease)
    {
        lock (_gate)
        {
            Slot slot = GetReservedSlot(lease);
            slot.Recording = false;
        }
        SignalWorker();
    }

    internal void CompleteConsumer(VulkanCanvasImageLease lease, bool deviceLost = false)
    {
        lock (_gate)
        {
            if (_generation is null || _generation.Resources.Generation != lease.Generation) return;
            Slot slot = _generation.Slots[lease.Slot];
            slot.ConsumerPending = false;
            if (deviceLost) _generation.ReleaseReason = VulkanCanvasReleaseReason.DeviceLost;
        }
        SignalWorker();
    }

    internal void ReportDeviceLost()
    {
        lock (_gate)
            if (_generation is not null)
                _generation.ReleaseReason = VulkanCanvasReleaseReason.DeviceLost;
        SealAdmission(VulkanCanvasReleaseReason.DeviceLost);
    }

    internal void SealAdmission(VulkanCanvasReleaseReason reason = VulkanCanvasReleaseReason.Retired)
    {
        CancellationDispatch? cancellation = null;
        lock (_gate)
        {
            if (!_stopRequested)
            {
                _stopRequested = true;
                _active = false;
            }
            if (_generation is not null)
            {
                foreach (Slot slot in _generation.Slots)
                    slot.Pinned = false;
                _pinnedSlot = -1;
                if (_terminalError is null)
                    _generation.ReleaseReason = reason;
                if (_generation.DrawCancellation is not null && !_generation.RetirementClaimed)
                    cancellation = PrepareCancellationLocked(_generation.DrawCancellation);
            }
        }
        if (cancellation is not null) DispatchCancellation(cancellation);
        SignalWorker();
    }

    private CancellationDispatch? PrepareCancellationLocked(CancellationTokenSource cancellation)
    {
        if (_cancellationStarted) return null;
        _cancellationStarted = true;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _cancelCallbacks = completion.Task;
        return new(cancellation, completion);
    }

    private static void DispatchCancellation(CancellationDispatch dispatch)
    {
        Task cancellation = dispatch.Cancellation.CancelAsync();
        _ = cancellation.ContinueWith(completed =>
        {
            if (completed.IsFaulted) dispatch.Completion.TrySetException(completed.Exception!.InnerExceptions);
            else if (completed.IsCanceled) dispatch.Completion.TrySetCanceled();
            else dispatch.Completion.TrySetResult();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    internal void AuthorizeRetirement()
    {
        lock (_gate) _retirementAuthorized = true;
        SignalWorker();
    }

    internal void RetainGraph(Exception? error = null)
    {
        lock (_gate)
        {
            _stopRequested = true;
            _active = false;
            _retained = true;
            _faulted = true;
            if (error is not null) AddTerminalErrorLocked(error);
        }
        if (error is not null && ReferenceEquals(Thread.CurrentThread, _thread)) NotifyFaultOwner();
        SignalWorker();
    }

    internal bool WaitForStop(int milliseconds = StopWaitMilliseconds)
    {
        if (milliseconds < 0) throw new ArgumentOutOfRangeException(nameof(milliseconds));
        bool stopped = !_started || _thread.Join(milliseconds);
        if (stopped)
        {
            bool disposeWake, reportReceipt;
            lock (_gate)
            {
                disposeWake = !_retained && _generation is null;
                reportReceipt = disposeWake && _terminalError is null;
            }
            if (disposeWake && Interlocked.Exchange(ref _wakeDisposed, 1) == 0)
            {
                _wake.Dispose();
                if (reportReceipt)
                {
                    try
                    {
                        VulkanCanvasTraceSource.Log.Retired(_producerSubmissionCount, _producerFenceCompletionCount,
                            _latestReadyReplacementCount, _maximumPendingProducerCount, SlotCount);
                    }
                    catch { }
                }
            }
        }
        return stopped;
    }

    public void Dispose()
    {
        SealAdmission();
        AuthorizeRetirement();
        if (!WaitForStop())
        {
            RetainGraph(new TimeoutException("Canvas worker did not stop within the bounded retirement wait."));
        }
    }

    private Slot GetReservedSlot(VulkanCanvasImageLease lease)
    {
        if (_generation is null || _generation.Resources.Generation != lease.Generation
            || (uint)lease.Slot >= SlotCount)
            throw new InvalidOperationException("The canvas recording reservation is stale.");
        Slot slot = _generation.Slots[lease.Slot];
        if (!slot.Recording || slot.Reservation != lease.Reservation || slot.View.Handle != lease.View.Handle)
            throw new InvalidOperationException("The canvas recording reservation is no longer active.");
        return slot;
    }

    private void SignalWorker()
    {
        if (Volatile.Read(ref _wakeDisposed) != 0) return;
        try { _wake.Set(); }
        catch (ObjectDisposedException) { }
    }

    private void Run()
    {
        try
        {
            while (true)
            {
                bool stop, retirementAuthorized, retained, faulted, idle;
                lock (_gate)
                {
                    stop = _stopRequested;
                    retirementAuthorized = _retirementAuthorized;
                    retained = _retained;
                    faulted = _faulted;
                    idle = !_active && _generation is null && _producerSlot < 0;
                }
                if (retained) return;
                if (stop && retirementAuthorized)
                {
                    if (!TryDrainAndRelease()) return;
                    lock (_gate) if (_generation is null) return;
                    _wake.WaitOne(10);
                    continue;
                }
                if (stop || faulted)
                {
                    _wake.WaitOne(100);
                    continue;
                }
                if (idle)
                {
                    // Activation and shutdown signal even if they precede this wait.
                    _wake.WaitOne();
                    continue;
                }

                if (_producerSlot >= 0)
                {
                    if (!PollProducer()) return;
                    continue;
                }

                bool active;
                uint width, height;
                long requestToken;
                Generation? generation;
                lock (_gate)
                {
                    active = _active;
                    width = _requestedWidth;
                    height = _requestedHeight;
                    requestToken = _requestToken;
                    generation = _generation;
                }
                if (generation is not null && (generation.Resources.PixelSize.Width != width
                    || generation.Resources.PixelSize.Height != height || generation.RequestToken != requestToken || !active))
                {
                    if (!TryDrainAndRelease()) return;
                    bool waitingForConsumer;
                    lock (_gate)
                        waitingForConsumer = ReferenceEquals(_generation, generation);
                    if (waitingForConsumer) _wake.WaitOne(100);
                    continue;
                }
                if (active && generation is null)
                {
                    if (!CreateGeneration(width, height, requestToken)) return;
                    continue;
                }
                if (active && generation is not null && TryStartProducer(generation))
                    continue;
                lock (_gate) if (_retained || _faulted) continue;
                _wake.WaitOne(10);
            }
        }
        catch (Exception error)
        {
            Fault(error, VulkanCanvasReleaseReason.Retired);
            while (true)
            {
                bool retained, retire;
                lock (_gate) { retained = _retained; retire = _retirementAuthorized; }
                if (retained) return;
                if (retire)
                {
                    if (!TryDrainAndRelease()) return;
                    lock (_gate) if (_generation is null) return;
                }
                _wake.WaitOne(100);
            }
        }
    }

    private bool CreateGeneration(uint width, uint height, long requestToken)
    {
        Generation? generation = null;
        try
        {
            _vk.GetPhysicalDeviceProperties(_physicalDevice, out PhysicalDeviceProperties properties);
            if (width > properties.Limits.MaxImageDimension2D || height > properties.Limits.MaxImageDimension2D)
                throw new NotSupportedException($"Canvas extent {width}x{height} exceeds the device image limit {properties.Limits.MaxImageDimension2D}.");
            if (width > properties.Limits.MaxFramebufferWidth || height > properties.Limits.MaxFramebufferHeight)
                throw new NotSupportedException($"Canvas extent {width}x{height} exceeds the framebuffer limit {properties.Limits.MaxFramebufferWidth}x{properties.Limits.MaxFramebufferHeight}.");
            Format format = Format.R8G8B8A8Unorm;
            ImageUsageFlags usage = ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.SampledBit;
            _vk.GetPhysicalDeviceFormatProperties(_physicalDevice, format, out FormatProperties formatFeatures);
            FormatFeatureFlags requiredFeatures = FormatFeatureFlags.ColorAttachmentBit | FormatFeatureFlags.SampledImageBit;
            if ((formatFeatures.OptimalTilingFeatures & requiredFeatures) != requiredFeatures)
                throw new NotSupportedException("RGBA8 optimal tiling does not support both colour attachment and sampled image use.");
            Result supported = _vk.GetPhysicalDeviceImageFormatProperties(_physicalDevice, format, ImageType.Type2D,
                ImageTiling.Optimal, usage, 0, out ImageFormatProperties formatProperties);
            VulkanRenderer.Check(supported, "query combined canvas image usage support");
            if ((formatProperties.SampleCounts & SampleCountFlags.Count1Bit) == 0
                || width > formatProperties.MaxExtent.Width || height > formatProperties.MaxExtent.Height)
                throw new NotSupportedException("The device cannot create a single-sample sampled colour-attachment image at the requested canvas extent.");
            generation = new Generation
            {
                Resources = new(_vk, _physicalDevice, _device, default, ++_nextGeneration, format, new Extent2D(width, height)),
                Slots = [new Slot(), new Slot(), new Slot()],
                DrawCancellation = new CancellationTokenSource(),
                RequestToken = requestToken
            };
            lock (_gate) _generation = generation;
            CreateRenderPass(generation);
            CreateSlots(generation);
            generation.Resources = generation.Resources with { RenderPass = generation.RenderPass };
            lock (_gate)
            {
                if (_requestToken != requestToken || !_active || _stopRequested)
                    return true;
            }
            generation.CreateAttempted = true;
            _registration.Create(generation.Resources);
            return true;
        }
        catch (Exception error)
        {
            Fault(error, error is VulkanRenderer.VulkanFailure { Result: Result.ErrorDeviceLost }
                ? VulkanCanvasReleaseReason.DeviceLost : VulkanCanvasReleaseReason.CreationFailed);
            return true;
        }
    }

    private void CreateRenderPass(Generation generation)
    {
        var attachment = new AttachmentDescription
        {
            Format = generation.Resources.ColourFormat,
            Samples = SampleCountFlags.Count1Bit,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            StencilLoadOp = AttachmentLoadOp.DontCare,
            StencilStoreOp = AttachmentStoreOp.DontCare,
            InitialLayout = ImageLayout.ColorAttachmentOptimal,
            FinalLayout = ImageLayout.ColorAttachmentOptimal
        };
        AttachmentReference colour = new(0, ImageLayout.ColorAttachmentOptimal);
        var subpass = new SubpassDescription
        {
            PipelineBindPoint = PipelineBindPoint.Graphics,
            ColorAttachmentCount = 1,
            PColorAttachments = &colour
        };
        var create = new RenderPassCreateInfo
        {
            SType = StructureType.RenderPassCreateInfo,
            AttachmentCount = 1,
            PAttachments = &attachment,
            SubpassCount = 1,
            PSubpasses = &subpass
        };
        VulkanRenderer.Check(_vk.CreateRenderPass(_device, &create, null, out generation.RenderPass), "create canvas render pass");
    }

    private void CreateSlots(Generation generation)
    {
        foreach (Slot slot in generation.Slots)
        {
            var create = new ImageCreateInfo
            {
                SType = StructureType.ImageCreateInfo,
                ImageType = ImageType.Type2D,
                Format = generation.Resources.ColourFormat,
                Extent = new Extent3D(generation.Resources.PixelSize.Width, generation.Resources.PixelSize.Height, 1),
                MipLevels = 1,
                ArrayLayers = 1,
                Samples = SampleCountFlags.Count1Bit,
                Tiling = ImageTiling.Optimal,
                Usage = ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.SampledBit,
                SharingMode = SharingMode.Exclusive,
                InitialLayout = ImageLayout.Undefined
            };
            VulkanRenderer.Check(_vk.CreateImage(_device, &create, null, out slot.Image), "create canvas image");
            _vk.GetImageMemoryRequirements(_device, slot.Image, out MemoryRequirements requirements);
            uint memoryType = FindMemoryType(requirements.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit);
            var allocation = new MemoryAllocateInfo
            {
                SType = StructureType.MemoryAllocateInfo,
                AllocationSize = requirements.Size,
                MemoryTypeIndex = memoryType
            };
            VulkanRenderer.Check(_vk.AllocateMemory(_device, &allocation, null, out slot.Memory), "allocate canvas image memory");
            VulkanRenderer.Check(_vk.BindImageMemory(_device, slot.Image, slot.Memory, 0), "bind canvas image memory");
            var view = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = slot.Image,
                ViewType = ImageViewType.Type2D,
                Format = generation.Resources.ColourFormat,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };
            VulkanRenderer.Check(_vk.CreateImageView(_device, &view, null, out slot.View), "create canvas image view");
            ImageView imageView = slot.View;
            var framebuffer = new FramebufferCreateInfo
            {
                SType = StructureType.FramebufferCreateInfo,
                RenderPass = generation.RenderPass,
                AttachmentCount = 1,
                PAttachments = &imageView,
                Width = generation.Resources.PixelSize.Width,
                Height = generation.Resources.PixelSize.Height,
                Layers = 1
            };
            VulkanRenderer.Check(_vk.CreateFramebuffer(_device, &framebuffer, null, out slot.Framebuffer), "create canvas framebuffer");
            slot.Ready = false;
        }
        var commandPool = new CommandPoolCreateInfo
        {
            SType = StructureType.CommandPoolCreateInfo,
            Flags = CommandPoolCreateFlags.ResetCommandBufferBit,
            QueueFamilyIndex = _graphicsFamily
        };
        VulkanRenderer.Check(_vk.CreateCommandPool(_device, &commandPool, null, out generation.CommandPool), "create canvas command pool");
        var commands = new CommandBufferAllocateInfo
        {
            SType = StructureType.CommandBufferAllocateInfo,
            CommandPool = generation.CommandPool,
            Level = CommandBufferLevel.Primary,
            CommandBufferCount = 1
        };
        VulkanRenderer.Check(_vk.AllocateCommandBuffers(_device, &commands, out generation.CommandBuffer), "allocate canvas command buffer");
        var fence = new FenceCreateInfo { SType = StructureType.FenceCreateInfo };
        VulkanRenderer.Check(_vk.CreateFence(_device, &fence, null, out generation.ProducerFence), "create canvas producer fence");
    }

    private bool TryStartProducer(Generation generation)
    {
        int slotIndex = -1;
        lock (_gate)
        {
            if (!_active || _stopRequested || _faulted || _retained
                || !ReferenceEquals(_generation, generation) || generation.RequestToken != _requestToken)
                return false;
            for (int index = 0; index < SlotCount; index++)
            {
                Slot slot = generation.Slots[index];
                if (index != _latestSlot && !slot.ProducerPending && !slot.ConsumerPending && !slot.Pinned && !slot.Recording)
                {
                    slotIndex = index;
                    slot.Ready = false;
                    slot.Recording = true;
                    break;
                }
            }
        }
        if (slotIndex < 0) return false;

        try
        {
            Fence fence = generation.ProducerFence;
            VulkanRenderer.Check(_vk.ResetFences(_device, 1, &fence), "reset canvas producer fence");
            VulkanRenderer.Check(_vk.ResetCommandBuffer(generation.CommandBuffer, 0), "reset canvas command buffer");
            var begin = new CommandBufferBeginInfo { SType = StructureType.CommandBufferBeginInfo, Flags = CommandBufferUsageFlags.OneTimeSubmitBit };
            VulkanRenderer.Check(_vk.BeginCommandBuffer(generation.CommandBuffer, &begin), "begin canvas commands");
            Slot slot = generation.Slots[slotIndex];
            var before = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                SrcAccessMask = slot.Initialised ? AccessFlags.ShaderReadBit : 0,
                DstAccessMask = AccessFlags.ColorAttachmentWriteBit,
                OldLayout = slot.Initialised ? ImageLayout.ShaderReadOnlyOptimal : ImageLayout.Undefined,
                NewLayout = ImageLayout.ColorAttachmentOptimal,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Image = slot.Image,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };
            _vk.CmdPipelineBarrier(generation.CommandBuffer,
                slot.Initialised ? PipelineStageFlags.FragmentShaderBit : PipelineStageFlags.TopOfPipeBit,
                PipelineStageFlags.ColorAttachmentOutputBit, 0, 0, null, 0, null, 1, &before);
            ClearValue clear = new() { Color = new ClearColorValue(0.08f, 0.08f, 0.08f, 1f) };
            var pass = new RenderPassBeginInfo
            {
                SType = StructureType.RenderPassBeginInfo,
                RenderPass = generation.RenderPass,
                Framebuffer = slot.Framebuffer,
                RenderArea = new Rect2D(new Offset2D(0, 0), generation.Resources.PixelSize),
                ClearValueCount = 1,
                PClearValues = &clear
            };
            _vk.CmdBeginRenderPass(generation.CommandBuffer, &pass, SubpassContents.Inline);
            _registration.Draw(new VulkanCanvasDraw(generation.Resources, generation.CommandBuffer,
                generation.DrawCancellation!.Token));
            _vk.CmdEndRenderPass(generation.CommandBuffer);
            var after = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                SrcAccessMask = AccessFlags.ColorAttachmentWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit,
                OldLayout = ImageLayout.ColorAttachmentOptimal,
                NewLayout = ImageLayout.ShaderReadOnlyOptimal,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Image = slot.Image,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };
            _vk.CmdPipelineBarrier(generation.CommandBuffer, PipelineStageFlags.ColorAttachmentOutputBit,
                PipelineStageFlags.FragmentShaderBit, 0, 0, null, 0, null, 1, &after);
            VulkanRenderer.Check(_vk.EndCommandBuffer(generation.CommandBuffer), "end canvas commands");
            lock (_gate)
            {
                if (!_active || _stopRequested || _faulted || _retained
                    || !ReferenceEquals(_generation, generation) || generation.RequestToken != _requestToken)
                {
                    generation.Slots[slotIndex].Recording = false;
                    return false;
                }
                generation.Slots[slotIndex].Recording = false;
                generation.Slots[slotIndex].ProducerPending = true;
                _producerSlot = slotIndex;
            }
            Result submitted = _submit(_graphicsQueue, generation.CommandBuffer, generation.ProducerFence);
            if (submitted == Result.Success)
            {
                _producerSubmissionCount++;
                _maximumPendingProducerCount = Math.Max(_maximumPendingProducerCount, 1);
            }
            VulkanRenderer.Check(submitted, "submit canvas producer");
            return true;
        }
        catch (OperationCanceledException) when (generation.DrawCancellation?.IsCancellationRequested == true)
        {
            lock (_gate) generation.Slots[slotIndex].Recording = false;
            return false;
        }
        catch (Exception error)
        {
            bool submissionUncertain;
            lock (_gate)
            {
                submissionUncertain = _producerSlot == slotIndex;
                generation.Slots[slotIndex].Recording = false;
                if (!submissionUncertain)
                {
                    generation.Slots[slotIndex].ProducerPending = false;
                    _producerSlot = -1;
                }
            }
            if (submissionUncertain && error is VulkanRenderer.VulkanFailure { Result: Result.ErrorDeviceLost })
            {
                lock (_gate)
                {
                    generation.Slots[slotIndex].ProducerPending = false;
                    _producerSlot = -1;
                }
                Fault(error, VulkanCanvasReleaseReason.DeviceLost);
            }
            else if (submissionUncertain)
                RetainGraph(error);
            else
                Fault(error, error is VulkanRenderer.VulkanFailure { Result: Result.ErrorDeviceLost }
                    ? VulkanCanvasReleaseReason.DeviceLost : VulkanCanvasReleaseReason.Retired);
            return false;
        }
    }

    private bool PollProducer()
    {
        Generation generation = _generation!;
        Fence fence = generation.ProducerFence;
        Result result = _vk.WaitForFences(_device, 1, &fence, true, PollNanoseconds);
        if (result == Result.Timeout) return true;
        if (result != Result.Success)
        {
            if (result == Result.ErrorDeviceLost)
            {
                lock (_gate)
                {
                    generation.Slots[_producerSlot].ProducerPending = false;
                    _producerSlot = -1;
                }
                Fault(new VulkanRenderer.VulkanFailure(result, "wait for canvas producer fence"), VulkanCanvasReleaseReason.DeviceLost);
                return true;
            }
            else
            {
                RetainGraph(new VulkanRenderer.VulkanFailure(result, "wait for canvas producer fence"));
            }
            return false;
        }
        int slotIndex = _producerSlot;
        bool publish;
        _producerFenceCompletionCount++;
        lock (_gate)
        {
            Slot slot = generation.Slots[slotIndex];
            slot.ProducerPending = false;
            slot.Initialised = true;
            _producerSlot = -1;
            publish = _active && !_stopRequested && !_faulted && !_retained
                && generation.RequestToken == _requestToken;
            slot.Ready = publish;
            if (publish)
            {
                if (_latestSlot >= 0 && _latestSlot != slotIndex)
                {
                    Slot previous = generation.Slots[_latestSlot];
                    if (previous.Ready && !previous.Pinned && !previous.Recording
                        && !previous.ConsumerPending && !previous.ProducerPending)
                        _latestReadyReplacementCount++;
                }
                _latestSlot = slotIndex;
            }
        }
        if (publish) NotifyOwner();
        return true;
    }

    private bool DrainAndRelease()
    {
        Generation? generation;
        lock (_gate) generation = _generation;
        if (generation is null) return true;
        if (_producerSlot >= 0)
        {
            Fence producerFence = generation.ProducerFence;
            Result result = _vk.WaitForFences(_device, 1, &producerFence, true, 2_000_000_000);
            if (result == Result.ErrorDeviceLost)
            {
                lock (_gate)
                {
                    generation.Slots[_producerSlot].ProducerPending = false;
                    _producerSlot = -1;
                    generation.ReleaseReason = VulkanCanvasReleaseReason.DeviceLost;
                }
                Fault(new VulkanRenderer.VulkanFailure(result, "wait for canvas producer retirement"), VulkanCanvasReleaseReason.DeviceLost);
            }
            else if (result != Result.Success)
            {
                RetainGraph(new TimeoutException($"Canvas producer completion is uncertain ({result}); Vulkan resources were retained."));
                return false;
            }
            if (result == Result.Success)
            {
                _producerFenceCompletionCount++;
                lock (_gate) { generation.Slots[_producerSlot].ProducerPending = false; _producerSlot = -1; }
            }
        }
        Task? cancellationTask;
        lock (_gate)
        {
            if (_retained) return false;
            if (_stopRequested && !_retirementAuthorized) return true;
            if (generation.Slots.Any(slot => slot.ConsumerPending || slot.Recording)) return true;
            cancellationTask = _cancelCallbacks;
            if (cancellationTask is not null && !cancellationTask.IsCompleted) return true;
            if (generation.RetirementClaimed) return false;
            generation.RetirementClaimed = true;
            foreach (Slot slot in generation.Slots) slot.Pinned = false;
            _pinnedSlot = _latestSlot = -1;
        }
        if (cancellationTask is { IsFaulted: true } or { IsCanceled: true })
        {
            try { cancellationTask.GetAwaiter().GetResult(); }
            catch (Exception error) { Fault(error, generation.ReleaseReason); }
        }
        SafeRelease(generation);
        if (!DestroyGeneration(generation)) return false;
        lock (_gate) if (ReferenceEquals(_generation, generation)) _generation = null;
        _cancellationStarted = false;
        return true;
    }

    private bool TryDrainAndRelease()
    {
        try { return DrainAndRelease(); }
        catch (Exception error)
        {
            RetainGraph(error);
            return false;
        }
    }

    private void SafeRelease(Generation generation)
    {
        if (!generation.CreateAttempted || generation.ReleaseCalled || _retained) return;
        generation.ReleaseCalled = true;
        try { _registration.Release(new VulkanCanvasRelease(generation.Resources, generation.ReleaseReason)); }
        catch (Exception error)
        {
            lock (_gate)
            {
                _retained = true;
                _faulted = true;
                _stopRequested = true;
                AddTerminalErrorLocked(error);
            }
            NotifyFaultOwner();
        }
    }

    private void NotifyOwner()
    {
        try { _registration.CaptureImageReady()?.Invoke(); }
        catch (Exception error) { Fault(error, VulkanCanvasReleaseReason.Retired); }
    }

    private void Fault(Exception error, VulkanCanvasReleaseReason reason)
    {
        lock (_gate)
        {
            _active = false;
            _stopRequested = true;
            _faulted = true;
            if (_generation is not null) _generation.ReleaseReason = reason;
            AddTerminalErrorLocked(error);
        }
        NotifyFaultOwner();
        SignalWorker();
    }

    private void AddTerminalErrorLocked(Exception error)
    {
        _terminalError = _terminalError is null ? error
            : new AggregateException("Canvas worker encountered multiple errors.", _terminalError, error);
    }

    private void NotifyFaultOwner()
    {
        lock (_gate)
        {
            if (_faultNotified) return;
            _faultNotified = true;
        }
        try { _registration.CaptureImageReady()?.Invoke(); }
        catch (Exception error) { lock (_gate) AddTerminalErrorLocked(error); }
    }

    private bool DestroyGeneration(Generation generation)
    {
        if (_retained) return false;
        foreach (Slot slot in generation.Slots)
        {
            if (slot.Framebuffer.Handle != 0) _vk.DestroyFramebuffer(_device, slot.Framebuffer, null);
            if (slot.View.Handle != 0) _vk.DestroyImageView(_device, slot.View, null);
            if (slot.Image.Handle != 0) _vk.DestroyImage(_device, slot.Image, null);
            if (slot.Memory.Handle != 0) _vk.FreeMemory(_device, slot.Memory, null);
        }
        if (generation.ProducerFence.Handle != 0) _vk.DestroyFence(_device, generation.ProducerFence, null);
        if (generation.CommandPool.Handle != 0) _vk.DestroyCommandPool(_device, generation.CommandPool, null);
        if (generation.RenderPass.Handle != 0) _vk.DestroyRenderPass(_device, generation.RenderPass, null);
        generation.DrawCancellation?.Dispose();
        return true;
    }

    private uint FindMemoryType(uint allowed, MemoryPropertyFlags required)
    {
        _vk.GetPhysicalDeviceMemoryProperties(_physicalDevice, out PhysicalDeviceMemoryProperties properties);
        for (uint index = 0; index < properties.MemoryTypeCount; index++)
            if ((allowed & (1u << (int)index)) != 0
                && (properties.MemoryTypes[(int)index].PropertyFlags & required) == required)
                return index;
        throw new NotSupportedException("No compatible device-local memory type is available for the canvas image.");
    }

    private sealed class Generation
    {
        internal required VulkanCanvasResources Resources;
        internal required Slot[] Slots;
        internal required long RequestToken;
        internal RenderPass RenderPass;
        internal CommandPool CommandPool;
        internal CommandBuffer CommandBuffer;
        internal Fence ProducerFence;
        internal CancellationTokenSource? DrawCancellation;
        internal bool CreateAttempted, ReleaseCalled;
        internal bool RetirementClaimed;
        internal VulkanCanvasReleaseReason ReleaseReason = VulkanCanvasReleaseReason.Retired;
    }

    private sealed record CancellationDispatch(CancellationTokenSource Cancellation,
        TaskCompletionSource Completion);

    private sealed class Slot
    {
        internal Image Image;
        internal DeviceMemory Memory;
        internal ImageView View;
        internal Framebuffer Framebuffer;
        internal long Reservation;
        internal bool Initialised, Ready, ProducerPending, ConsumerPending, Pinned, Recording;
    }
}
