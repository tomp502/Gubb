using System.Runtime.InteropServices;
using System.Text;
using Silk.NET.Vulkan;

namespace Gubb.Paint;

internal enum PaintVulkanProducerState { Starting, Ready, Unavailable, DeviceLost, Retiring, Retired, Retained, Failed }
internal enum PaintVulkanRetirementStatus { Retired, Retained, Failed }

internal sealed record PaintVulkanRetirementResult(PaintVulkanRetirementStatus Status, Exception? Error,
    bool DeviceLost = false);

internal readonly record struct PaintVulkanSnapshotDrawContext(Vk Api, CommandBuffer CommandBuffer,
    Extent2D PixelSize, ReadOnlyMemory<uint> Pixels);

internal sealed class PaintVulkanReadback
{
    private readonly byte[] _rgba8;

    internal long Revision { get; }
    internal long Generation { get; }
    internal uint Width { get; }
    internal uint Height { get; }
    internal ReadOnlyMemory<byte> Rgba8 => _rgba8;

    internal PaintVulkanReadback(long revision, long generation, uint width, uint height, byte[] rgba8)
    {
        ArgumentNullException.ThrowIfNull(rgba8);
        if (rgba8.Length != checked((int)(width * height * 4)))
            throw new ArgumentException("The readback byte length does not match its RGBA8 extent.", nameof(rgba8));
        Revision = revision;
        Generation = generation;
        Width = width;
        Height = height;
        _rgba8 = rgba8;
    }
}

/// <summary>Runs Paint's private fixed-size offscreen Vulkan readback without a surface or swapchain.</summary>
internal sealed unsafe class PaintVulkanProducer
{
    private const uint Width = PaintVulkanDrawing.CanvasWidth;
    private const uint Height = PaintVulkanDrawing.CanvasHeight;
    private const ulong FencePollNanoseconds = 1_000_000;
    private const long RetirementTimeoutMilliseconds = 2_000;
    private static readonly object RetainedGate = new();
    private static readonly List<PaintVulkanProducer> Retained = [];

    private readonly object _gate = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly Action<PaintVulkanSnapshotDrawContext> _record;
    private readonly Action<PaintVulkanReadback> _frameReady;
    private readonly Action<PaintVulkanProducerState, Exception?> _stateChanged;
    private readonly Thread _thread;
    private readonly TaskCompletionSource<PaintVulkanRetirementResult> _retirement =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Snapshot? _pending;
    private PaintVulkanProducerState _state = PaintVulkanProducerState.Starting;
    private bool _sealed, _retained, _deviceLost, _workerExited;
    private long _sealedAt;
    private long _lastAcceptedGeneration = long.MinValue;
    private long _lastAcceptedRevision = long.MinValue;
    private Exception? _terminalError;

    private Vk? _vk;
    private Instance _instance;
    private PhysicalDevice _physicalDevice;
    private Device _device;
    private Queue _queue;
    private uint _queueFamily;
    private Image _image;
    private DeviceMemory _imageMemory;
    private ImageView _view;
    private RenderPass _renderPass;
    private Framebuffer _framebuffer;
    private Silk.NET.Vulkan.Buffer _readbackBuffer;
    private DeviceMemory _readbackMemory;
    private nint _mapped;
    private bool _memoryCoherent;
    private CommandPool _commandPool;
    private CommandBuffer _commandBuffer;
    private Fence _fence;
    private bool _imageInitialised;

    internal PaintVulkanProducerState State { get { lock (_gate) return _state; } }
    internal Task<PaintVulkanRetirementResult> Retirement => _retirement.Task;

    internal PaintVulkanProducer(Action<PaintVulkanSnapshotDrawContext> record,
        Action<PaintVulkanReadback> frameReady,
        Action<PaintVulkanProducerState, Exception?> stateChanged)
    {
        _record = record ?? throw new ArgumentNullException(nameof(record));
        _frameReady = frameReady ?? throw new ArgumentNullException(nameof(frameReady));
        _stateChanged = stateChanged ?? throw new ArgumentNullException(nameof(stateChanged));
        _thread = new Thread(Run) { IsBackground = true, Name = "Gubb Paint offscreen Vulkan" };
        try { _thread.Start(); }
        catch (Exception error)
        {
            _workerExited = true;
            _state = PaintVulkanProducerState.Failed;
            _terminalError = error;
            _retirement.TrySetResult(new(PaintVulkanRetirementStatus.Failed, error));
            throw;
        }
    }

    internal bool Submit(PaintVulkanSnapshot snapshot, long generation)
    {
        ArgumentNullException.ThrowIfNull(snapshot.Pixels);
        if (snapshot.Pixels.Length != checked((int)(Width * Height)))
            throw new ArgumentException($"Paint snapshots must contain exactly {Width * Height} pixels.", nameof(snapshot));
        lock (_gate)
        {
            if (_sealed || _workerExited || _state is PaintVulkanProducerState.Unavailable or PaintVulkanProducerState.Failed
                or PaintVulkanProducerState.DeviceLost or PaintVulkanProducerState.Retained or PaintVulkanProducerState.Retired)
                return false;
            if (generation < _lastAcceptedGeneration ||
                (generation == _lastAcceptedGeneration && snapshot.Revision <= _lastAcceptedRevision)) return false;
            _lastAcceptedGeneration = generation;
            _lastAcceptedRevision = snapshot.Revision;
            _pending = new(snapshot.Revision, generation, snapshot.Pixels);
        }
        try { _wake.Set(); }
        catch (ObjectDisposedException) { return false; }
        return true;
    }

    /// <summary>Stops admission and discards the pending CPU snapshot without waiting for the worker.</summary>
    internal void Seal()
    {
        lock (_gate)
        {
            if (_sealed) return;
            _sealed = true;
            _sealedAt = Environment.TickCount64;
            _pending = null;
        }
        try { _wake.Set(); }
        catch (ObjectDisposedException) { }
    }

    private void Run()
    {
        Exception? failure = null;
        bool unavailable = false;
        PaintVulkanRetirementStatus retirementStatus;
        try
        {
            NotifyState(PaintVulkanProducerState.Starting, null);
            try { InitializeVulkan(); }
            catch (NoVulkanDeviceException error)
            {
                unavailable = true;
                failure = error;
                NotifyState(PaintVulkanProducerState.Unavailable, error);
                throw;
            }
            catch (DllNotFoundException error)
            {
                unavailable = true;
                failure = error;
                NotifyState(PaintVulkanProducerState.Unavailable, error);
                throw;
            }
            catch (EntryPointNotFoundException error)
            {
                unavailable = true;
                failure = error;
                NotifyState(PaintVulkanProducerState.Unavailable, error);
                throw;
            }

            NotifyState(PaintVulkanProducerState.Ready, null);
            while (true)
            {
                Snapshot? snapshot;
                lock (_gate)
                {
                    if (_sealed && _pending is null) break;
                    snapshot = _pending;
                    _pending = null;
                }
                if (snapshot is null)
                {
                    _wake.WaitOne();
                    continue;
                }

                PaintVulkanReadback readback = RenderAndReadback(snapshot);
                bool publish;
                lock (_gate) publish = !_sealed;
                if (publish) _frameReady(readback);
            }
            NotifyState(PaintVulkanProducerState.Retiring, null);
        }
        catch (VulkanCompletionUnknownException error)
        {
            failure = AddFailure(failure, error);
            if (error.DeviceLost)
            {
                _deviceLost = true;
                NotifyState(PaintVulkanProducerState.DeviceLost, error);
            }
            _retained = true;
        }
        catch (Exception error)
        {
            failure = AddFailure(failure, error);
            if (error is VulkanResultException { Result: Result.ErrorDeviceLost })
            {
                _deviceLost = true;
                NotifyState(PaintVulkanProducerState.DeviceLost, error);
            }
        }

        if (!_retained)
        {
            try { DestroyNativeResources(); }
            catch (Exception error)
            {
                failure = AddFailure(failure, error);
                _retained = true;
            }
        }

        lock (_gate)
            if (_terminalError is not null) failure = AddFailure(failure, _terminalError);

        if (_retained)
        {
            RetainNativeGraph();
            retirementStatus = PaintVulkanRetirementStatus.Retained;
            NotifyState(PaintVulkanProducerState.Retained, failure);
        }
        else if (failure is not null)
        {
            retirementStatus = PaintVulkanRetirementStatus.Failed;
            NotifyState(unavailable ? PaintVulkanProducerState.Unavailable : PaintVulkanProducerState.Failed, failure);
        }
        else
        {
            retirementStatus = PaintVulkanRetirementStatus.Retired;
            NotifyState(PaintVulkanProducerState.Retired, null);
        }

        lock (_gate)
        {
            _workerExited = true;
            _terminalError = failure;
        }
        _retirement.TrySetResult(new(retirementStatus, failure, _deviceLost));
        _wake.Dispose();
    }

    private void InitializeVulkan()
    {
        _vk = Vk.GetApi();
        byte[] appName = Encoding.UTF8.GetBytes("Gubb Paint offscreen\0");
        fixed (byte* name = appName)
        {
            var app = new ApplicationInfo
            {
                SType = StructureType.ApplicationInfo,
                PApplicationName = name,
                ApplicationVersion = 1,
                PEngineName = name,
                EngineVersion = 1,
                ApiVersion = Vk.Version10
            };
            var create = new InstanceCreateInfo
            {
                SType = StructureType.InstanceCreateInfo,
                PApplicationInfo = &app
            };
            Check(_vk.CreateInstance(&create, null, out _instance), "create offscreen Paint Vulkan instance");
        }

        uint count = 0;
        Check(_vk.EnumeratePhysicalDevices(_instance, &count, null), "count offscreen Paint Vulkan devices");
        if (count == 0) throw new NoVulkanDeviceException("The Vulkan loader exposes no physical device for Paint readback.");
        var devices = new PhysicalDevice[count];
        fixed (PhysicalDevice* data = devices)
            Check(_vk.EnumeratePhysicalDevices(_instance, &count, data), "enumerate offscreen Paint Vulkan devices");

        var candidates = new List<(PhysicalDevice Device, uint QueueFamily, int Preference)>();
        foreach (PhysicalDevice device in devices)
        {
            if (!SupportsReadback(device, out uint family)) continue;
            _vk.GetPhysicalDeviceProperties(device, out PhysicalDeviceProperties properties);
            int preference = properties.DeviceType switch
            {
                PhysicalDeviceType.DiscreteGpu => 0,
                PhysicalDeviceType.IntegratedGpu => 1,
                PhysicalDeviceType.VirtualGpu => 2,
                PhysicalDeviceType.Cpu => 3,
                _ => 4
            };
            candidates.Add((device, family, preference));
        }
        if (candidates.Count == 0)
            throw new NoVulkanDeviceException("No Vulkan physical device supports the fixed RGBA8 color-attachment and transfer-source extent.");

        Exception? candidateFailure = null;
        foreach ((PhysicalDevice device, uint queueFamily, _) in candidates.OrderBy(candidate => candidate.Preference))
        {
            try
            {
                CreateDevice(device, queueFamily);
                CreateNativeResources();
                return;
            }
            catch (Exception error)
            {
                candidateFailure = AddFailure(candidateFailure, error);
                DestroyDeviceResources();
                if (_device.Handle != 0) _vk.DestroyDevice(_device, null);
                _device = default;
                _queue = default;
                _physicalDevice = default;
                _queueFamily = 0;
                if (error is VulkanResultException { Result: Result.ErrorDeviceLost })
                    throw new VulkanCompletionUnknownException(true, "The Vulkan device was lost during Paint producer setup.", candidateFailure);
            }
        }
        throw new NoVulkanDeviceException("No Vulkan physical device could create Paint's bounded offscreen resources.", candidateFailure);
    }

    private bool SupportsReadback(PhysicalDevice physicalDevice, out uint graphicsFamily)
    {
        graphicsFamily = 0;
        _vk!.GetPhysicalDeviceFormatProperties(physicalDevice, Format.R8G8B8A8Unorm, out FormatProperties format);
        FormatFeatureFlags required = FormatFeatureFlags.ColorAttachmentBit | FormatFeatureFlags.TransferSrcBit;
        if ((format.OptimalTilingFeatures & required) != required) return false;
        Result formatResult = _vk.GetPhysicalDeviceImageFormatProperties(physicalDevice, Format.R8G8B8A8Unorm,
            ImageType.Type2D, ImageTiling.Optimal, ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.TransferSrcBit,
            0, out ImageFormatProperties imageProperties);
        if (formatResult != Result.Success || Width > imageProperties.MaxExtent.Width || Height > imageProperties.MaxExtent.Height
            || (imageProperties.SampleCounts & SampleCountFlags.Count1Bit) == 0) return false;

        uint familyCount = 0;
        _vk.GetPhysicalDeviceQueueFamilyProperties(physicalDevice, &familyCount, null);
        var families = new QueueFamilyProperties[familyCount];
        fixed (QueueFamilyProperties* data = families)
            _vk.GetPhysicalDeviceQueueFamilyProperties(physicalDevice, &familyCount, data);
        for (uint index = 0; index < familyCount; index++)
        {
            if (families[index].QueueCount == 0 || (families[index].QueueFlags & QueueFlags.GraphicsBit) == 0) continue;
            graphicsFamily = index;
            return true;
        }
        return false;
    }

    private void CreateDevice(PhysicalDevice physicalDevice, uint queueFamily)
    {
        float priority = 1;
        var queue = new DeviceQueueCreateInfo
        {
            SType = StructureType.DeviceQueueCreateInfo,
            QueueFamilyIndex = queueFamily,
            QueueCount = 1,
            PQueuePriorities = &priority
        };
        var create = new DeviceCreateInfo
        {
            SType = StructureType.DeviceCreateInfo,
            QueueCreateInfoCount = 1,
            PQueueCreateInfos = &queue
        };
        Check(_vk!.CreateDevice(physicalDevice, &create, null, out _device), "create offscreen Paint Vulkan device");
        _physicalDevice = physicalDevice;
        _queueFamily = queueFamily;
        _vk.GetDeviceQueue(_device, queueFamily, 0, out _queue);
    }

    private void CreateNativeResources()
    {
        var image = new ImageCreateInfo
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Format = Format.R8G8B8A8Unorm,
            Extent = new Extent3D(Width, Height, 1),
            MipLevels = 1,
            ArrayLayers = 1,
            Samples = SampleCountFlags.Count1Bit,
            Tiling = ImageTiling.Optimal,
            Usage = ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.TransferSrcBit,
            SharingMode = SharingMode.Exclusive,
            InitialLayout = ImageLayout.Undefined
        };
        Check(_vk!.CreateImage(_device, &image, null, out _image), "create Paint offscreen image");
        _vk.GetImageMemoryRequirements(_device, _image, out MemoryRequirements imageRequirements);
        _vk.GetPhysicalDeviceMemoryProperties(_physicalDevice, out PhysicalDeviceMemoryProperties memoryProperties);
        uint imageMemoryType = FindMemoryType(memoryProperties, imageRequirements.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit,
            preferCoherent: false, out _);
        var allocation = new MemoryAllocateInfo
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = imageRequirements.Size,
            MemoryTypeIndex = imageMemoryType
        };
        Check(_vk.AllocateMemory(_device, &allocation, null, out _imageMemory), "allocate Paint offscreen image memory");
        Check(_vk.BindImageMemory(_device, _image, _imageMemory, 0), "bind Paint offscreen image memory");

        var view = new ImageViewCreateInfo
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = _image,
            ViewType = ImageViewType.Type2D,
            Format = Format.R8G8B8A8Unorm,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
        };
        Check(_vk.CreateImageView(_device, &view, null, out _view), "create Paint offscreen image view");
        CreateRenderPass();
        ImageView imageView = _view;
        var framebuffer = new FramebufferCreateInfo
        {
            SType = StructureType.FramebufferCreateInfo,
            RenderPass = _renderPass,
            AttachmentCount = 1,
            PAttachments = &imageView,
            Width = Width,
            Height = Height,
            Layers = 1
        };
        Check(_vk.CreateFramebuffer(_device, &framebuffer, null, out _framebuffer), "create Paint offscreen framebuffer");
        CreateReadbackBuffer(memoryProperties);
        CreateCommandBuffer();
        var fence = new FenceCreateInfo { SType = StructureType.FenceCreateInfo, Flags = FenceCreateFlags.SignaledBit };
        Check(_vk.CreateFence(_device, &fence, null, out _fence), "create Paint offscreen fence");
    }

    private void CreateRenderPass()
    {
        var attachment = new AttachmentDescription
        {
            Format = Format.R8G8B8A8Unorm,
            Samples = SampleCountFlags.Count1Bit,
            LoadOp = AttachmentLoadOp.DontCare,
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
        var dependency = new SubpassDependency
        {
            SrcSubpass = Vk.SubpassExternal,
            DstSubpass = 0,
            SrcStageMask = PipelineStageFlags.ColorAttachmentOutputBit,
            DstStageMask = PipelineStageFlags.ColorAttachmentOutputBit,
            DstAccessMask = AccessFlags.ColorAttachmentWriteBit
        };
        var create = new RenderPassCreateInfo
        {
            SType = StructureType.RenderPassCreateInfo,
            AttachmentCount = 1,
            PAttachments = &attachment,
            SubpassCount = 1,
            PSubpasses = &subpass,
            DependencyCount = 1,
            PDependencies = &dependency
        };
        Check(_vk!.CreateRenderPass(_device, &create, null, out _renderPass), "create Paint offscreen render pass");
    }

    private void CreateReadbackBuffer(PhysicalDeviceMemoryProperties memoryProperties)
    {
        ulong byteCount = checked((ulong)Width * Height * 4);
        var buffer = new BufferCreateInfo
        {
            SType = StructureType.BufferCreateInfo,
            Size = byteCount,
            Usage = BufferUsageFlags.TransferDstBit,
            SharingMode = SharingMode.Exclusive
        };
        Check(_vk!.CreateBuffer(_device, &buffer, null, out _readbackBuffer), "create Paint readback buffer");
        _vk.GetBufferMemoryRequirements(_device, _readbackBuffer, out MemoryRequirements requirements);
        uint memoryType = FindMemoryType(memoryProperties, requirements.MemoryTypeBits,
            MemoryPropertyFlags.HostVisibleBit, preferCoherent: true, out _memoryCoherent);
        var allocation = new MemoryAllocateInfo
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = requirements.Size,
            MemoryTypeIndex = memoryType
        };
        Check(_vk.AllocateMemory(_device, &allocation, null, out _readbackMemory), "allocate Paint readback memory");
        Check(_vk.BindBufferMemory(_device, _readbackBuffer, _readbackMemory, 0), "bind Paint readback memory");
        void* data = null;
        Check(_vk.MapMemory(_device, _readbackMemory, 0, requirements.Size, 0, &data), "map Paint readback memory");
        _mapped = (nint)data;
    }

    private void CreateCommandBuffer()
    {
        var pool = new CommandPoolCreateInfo
        {
            SType = StructureType.CommandPoolCreateInfo,
            Flags = CommandPoolCreateFlags.ResetCommandBufferBit,
            QueueFamilyIndex = _queueFamily
        };
        Check(_vk!.CreateCommandPool(_device, &pool, null, out _commandPool), "create Paint offscreen command pool");
        var commands = new CommandBufferAllocateInfo
        {
            SType = StructureType.CommandBufferAllocateInfo,
            CommandPool = _commandPool,
            Level = CommandBufferLevel.Primary,
            CommandBufferCount = 1
        };
        Check(_vk.AllocateCommandBuffers(_device, &commands, out _commandBuffer), "allocate Paint offscreen command buffer");
    }

    private PaintVulkanReadback RenderAndReadback(Snapshot snapshot)
    {
        Fence fence = _fence;
        Check(_vk!.ResetFences(_device, 1, &fence), "reset Paint offscreen fence");
        Check(_vk.ResetCommandBuffer(_commandBuffer, 0), "reset Paint offscreen command buffer");
        var begin = new CommandBufferBeginInfo
        {
            SType = StructureType.CommandBufferBeginInfo,
            Flags = CommandBufferUsageFlags.OneTimeSubmitBit
        };
        Check(_vk.BeginCommandBuffer(_commandBuffer, &begin), "begin Paint offscreen commands");

        var before = new ImageMemoryBarrier
        {
            SType = StructureType.ImageMemoryBarrier,
            SrcAccessMask = _imageInitialised ? AccessFlags.TransferReadBit : 0,
            DstAccessMask = AccessFlags.ColorAttachmentWriteBit,
            OldLayout = _imageInitialised ? ImageLayout.TransferSrcOptimal : ImageLayout.Undefined,
            NewLayout = ImageLayout.ColorAttachmentOptimal,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = _image,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
        };
        _vk.CmdPipelineBarrier(_commandBuffer,
            _imageInitialised ? PipelineStageFlags.TransferBit : PipelineStageFlags.TopOfPipeBit,
            PipelineStageFlags.ColorAttachmentOutputBit, 0, 0, null, 0, null, 1, &before);

        var pass = new RenderPassBeginInfo
        {
            SType = StructureType.RenderPassBeginInfo,
            RenderPass = _renderPass,
            Framebuffer = _framebuffer,
            RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D(Width, Height))
        };
        _vk.CmdBeginRenderPass(_commandBuffer, &pass, SubpassContents.Inline);
        _record(new PaintVulkanSnapshotDrawContext(_vk, _commandBuffer, new Extent2D(Width, Height), snapshot.Pixels));
        _vk.CmdEndRenderPass(_commandBuffer);

        var imageAfter = new ImageMemoryBarrier
        {
            SType = StructureType.ImageMemoryBarrier,
            SrcAccessMask = AccessFlags.ColorAttachmentWriteBit,
            DstAccessMask = AccessFlags.TransferReadBit,
            OldLayout = ImageLayout.ColorAttachmentOptimal,
            NewLayout = ImageLayout.TransferSrcOptimal,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = _image,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
        };
        _vk.CmdPipelineBarrier(_commandBuffer, PipelineStageFlags.ColorAttachmentOutputBit,
            PipelineStageFlags.TransferBit, 0, 0, null, 0, null, 1, &imageAfter);
        var copy = new BufferImageCopy
        {
            BufferOffset = 0,
            BufferRowLength = 0,
            BufferImageHeight = 0,
            ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
            ImageOffset = new Offset3D(0, 0, 0),
            ImageExtent = new Extent3D(Width, Height, 1)
        };
        _vk.CmdCopyImageToBuffer(_commandBuffer, _image, ImageLayout.TransferSrcOptimal, _readbackBuffer, 1, &copy);
        var hostAfter = new BufferMemoryBarrier
        {
            SType = StructureType.BufferMemoryBarrier,
            SrcAccessMask = AccessFlags.TransferWriteBit,
            DstAccessMask = AccessFlags.HostReadBit,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Buffer = _readbackBuffer,
            Offset = 0,
            Size = checked((ulong)Width * Height * 4)
        };
        _vk.CmdPipelineBarrier(_commandBuffer, PipelineStageFlags.TransferBit,
            PipelineStageFlags.HostBit, 0, 0, null, 1, &hostAfter, 0, null);
        Check(_vk.EndCommandBuffer(_commandBuffer), "end Paint offscreen commands");

        CommandBuffer commandBuffer = _commandBuffer;
        var submit = new SubmitInfo
        {
            SType = StructureType.SubmitInfo,
            CommandBufferCount = 1,
            PCommandBuffers = &commandBuffer
        };
        Result submitted = _vk.QueueSubmit(_queue, 1, &submit, _fence);
        if (submitted != Result.Success)
        {
            _deviceLost |= submitted == Result.ErrorDeviceLost;
            if (_deviceLost)
                throw new VulkanCompletionUnknownException(true, "Paint offscreen queue submission completion is unknown.",
                    new VulkanResultException(submitted, "submit Paint offscreen commands"));
            Check(submitted, "submit Paint offscreen commands");
        }
        while (true)
        {
            Result waited = _vk.WaitForFences(_device, 1, &fence, true, FencePollNanoseconds);
            if (waited == Result.Success) break;
            if (waited != Result.Timeout)
            {
                _deviceLost |= waited == Result.ErrorDeviceLost;
                throw new VulkanCompletionUnknownException(_deviceLost,
                    $"Paint offscreen fence completion is unknown ({waited}).", new VulkanResultException(waited, "wait for Paint offscreen fence"));
            }
            if (IsRetirementTimedOut())
                throw new VulkanCompletionUnknownException(false,
                    "The Paint producer fence did not complete within the bounded shutdown wait.");
        }

        _imageInitialised = true;
        if (!_memoryCoherent)
        {
            var range = new MappedMemoryRange
            {
                SType = StructureType.MappedMemoryRange,
                Memory = _readbackMemory,
                Offset = 0,
                Size = ulong.MaxValue
            };
            Check(_vk.InvalidateMappedMemoryRanges(_device, 1, &range), "invalidate noncoherent Paint readback memory");
        }
        byte[] rgba = new byte[checked((int)(Width * Height * 4))];
        Marshal.Copy(_mapped, rgba, 0, rgba.Length);
        return new PaintVulkanReadback(snapshot.Revision, snapshot.Generation, Width, Height, rgba);
    }

    private bool IsRetirementTimedOut()
    {
        lock (_gate) return _sealed && _sealedAt != 0 && Environment.TickCount64 - _sealedAt >= RetirementTimeoutMilliseconds;
    }

    private static uint FindMemoryType(PhysicalDeviceMemoryProperties properties, uint allowed,
        MemoryPropertyFlags required, bool preferCoherent, out bool coherent)
    {
        uint fallback = uint.MaxValue;
        coherent = false;
        for (uint index = 0; index < properties.MemoryTypeCount; index++)
        {
            if ((allowed & (1u << (int)index)) == 0) continue;
            MemoryPropertyFlags flags = properties.MemoryTypes[(int)index].PropertyFlags;
            if ((flags & required) != required) continue;
            bool typeCoherent = (flags & MemoryPropertyFlags.HostCoherentBit) != 0;
            if (!preferCoherent || typeCoherent)
            {
                coherent = typeCoherent;
                return index;
            }
            fallback = index;
        }
        if (fallback != uint.MaxValue)
        {
            coherent = false;
            return fallback;
        }
        throw new NoVulkanDeviceException($"No compatible Vulkan memory type has the required flags {required}.");
    }

    private void DestroyNativeResources()
    {
        if (_device.Handle != 0) DestroyDeviceResources();
        if (_device.Handle != 0)
        {
            _vk!.DestroyDevice(_device, null);
            _device = default;
        }
        if (_instance.Handle != 0)
        {
            _vk!.DestroyInstance(_instance, null);
            _instance = default;
        }
        _vk?.Dispose();
        _vk = null;
    }

    private void DestroyDeviceResources()
    {
        if (_mapped != 0 && _readbackMemory.Handle != 0)
        {
            _vk!.UnmapMemory(_device, _readbackMemory);
            _mapped = 0;
        }
        if (_readbackBuffer.Handle != 0) { _vk!.DestroyBuffer(_device, _readbackBuffer, null); _readbackBuffer = default; }
        if (_readbackMemory.Handle != 0) { _vk!.FreeMemory(_device, _readbackMemory, null); _readbackMemory = default; }
        if (_framebuffer.Handle != 0) { _vk!.DestroyFramebuffer(_device, _framebuffer, null); _framebuffer = default; }
        if (_view.Handle != 0) { _vk!.DestroyImageView(_device, _view, null); _view = default; }
        if (_image.Handle != 0) { _vk!.DestroyImage(_device, _image, null); _image = default; }
        if (_imageMemory.Handle != 0) { _vk!.FreeMemory(_device, _imageMemory, null); _imageMemory = default; }
        if (_fence.Handle != 0) { _vk!.DestroyFence(_device, _fence, null); _fence = default; }
        if (_commandPool.Handle != 0) { _vk!.DestroyCommandPool(_device, _commandPool, null); _commandPool = default; _commandBuffer = default; }
        if (_renderPass.Handle != 0) { _vk!.DestroyRenderPass(_device, _renderPass, null); _renderPass = default; }
    }

    private void RetainNativeGraph()
    {
        lock (_gate) _retained = true;
        lock (RetainedGate) Retained.Add(this);
    }

    private void NotifyState(PaintVulkanProducerState state, Exception? error)
    {
        lock (_gate)
        {
            if (_sealed && state is not (PaintVulkanProducerState.DeviceLost or PaintVulkanProducerState.Retained)) return;
            _state = state;
        }
        try { _stateChanged(state, error); }
        catch (Exception callbackError)
        {
            lock (_gate)
            {
                _terminalError = AddFailure(_terminalError, callbackError);
                if (!_sealed)
                {
                    _sealed = true;
                    _sealedAt = Environment.TickCount64;
                    _pending = null;
                }
            }
            try { _wake.Set(); } catch (ObjectDisposedException) { }
        }
    }

    private static Exception AddFailure(Exception? first, Exception next) => first is null
        ? next
        : new AggregateException("Paint offscreen Vulkan producer encountered multiple failures.", first, next);

    private static void Check(Result result, string operation)
    {
        if (result != Result.Success) throw new VulkanResultException(result, operation);
    }

    private sealed record Snapshot(long Revision, long Generation, uint[] Pixels);
    private sealed class NoVulkanDeviceException(string message, Exception? inner = null)
        : InvalidOperationException(message, inner);
    private sealed class VulkanResultException(Result result, string operation)
        : InvalidOperationException($"Vulkan failed to {operation} ({result}).")
    {
        internal Result Result { get; } = result;
    }
    private sealed class VulkanCompletionUnknownException(bool deviceLost, string message, Exception? inner = null)
        : InvalidOperationException(message, inner)
    {
        internal bool DeviceLost { get; } = deviceLost;
    }
}
