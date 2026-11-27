using System.Runtime.InteropServices;
using System.Diagnostics;
using Gubb.Hosting;
using Gubb.Hosting.Vulkan;
using Silk.NET.Core;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using Semaphore = Silk.NET.Vulkan.Semaphore;

namespace Gubb.Playground.Shared;

internal sealed unsafe class AppVulkanRenderer : IDisposable
{
    private const ulong WaitNanoseconds = 1_000_000;
    private readonly Vk _vk = Vk.GetApi();
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private Instance _instance;
    private SurfaceKHR _surface;
    private KhrSurface? _surfaceApi;
    private KhrSwapchain? _swapchainApi;
    private KhrGetPhysicalDeviceProperties2? _propertiesApi;
    private PhysicalDevice _physicalDevice;
    private Device _device;
    private Queue _graphicsQueue;
    private Queue _presentQueue;
    private uint _graphicsFamily;
    private uint _presentFamily;
    private CommandPool _commandPool;
    private CommandBuffer _commandBuffer;
    private Fence _frameFence;
    private Semaphore _acquireSemaphore;
    private SwapchainKHR _swapchain;
    private ImageView[] _views = [];
    private Framebuffer[] _framebuffers = [];
    private Semaphore[] _presentSemaphores = [];
    private Fence[] _presentFences = [];
    private Fence _pendingPresentFence;
    private RenderPass _renderPass;
    private Extent2D _extent;
    private uint _requestedWidth;
    private uint _requestedHeight;
    private bool _framePending;
    private bool _presentFenceSupported;
    private bool _surfaceMaintenanceAvailable;
    private bool _recreateRequested;
    private bool _presentationStarted;
    private bool _sustainedDeferralLogged;
    private long _deferralStartedAt;
    private long _lastDeferralLogAt;
    private string? _deferralReason;
    private bool _disposed;
    private string _deviceDescription = "no device selected";
    private VulkanChromeRecorder? _chromeRecorder;
    private VulkanChromeRecorder.Frame? _preparedChromeFrame;
    private VulkanChromeRecorder.Frame? _pendingChromeFrame;
    private readonly bool _drawGubbFrame;
    private bool _acquiredImageOutstanding;
    private bool _submissionOutcomeUncertain;
    private bool _presentationOutcomeUncertain;
    private bool _renderedSemaphoreOutstanding;
    private bool _deviceLost;
    private readonly bool _strictPresentationRetirement;
    private readonly TimeSpan? _retirementTimeout;
    private long _retirementDeadline;
    private bool _boundedDisposeAttempted;
    private bool _boundedDisposeSucceeded;
    private Exception? _boundedDisposeFailure;

    private AppVulkanRenderer(bool drawGubbFrame, bool requirePresentationFences, TimeSpan? retirementTimeout)
    {
        _drawGubbFrame = drawGubbFrame;
        _strictPresentationRetirement = drawGubbFrame || requirePresentationFences;
        _retirementTimeout = retirementTimeout;
    }

    internal static AppVulkanRenderer Create(string platformSurfaceExtension,
        Func<Vk, Instance, SurfaceKHR> createSurface, bool drawGubbFrame = false,
        bool requirePresentationFences = false, Action<AppVulkanRenderer>? retainAfterStartupCleanupFailure = null,
        TimeSpan? retirementTimeout = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(platformSurfaceExtension);
        ArgumentNullException.ThrowIfNull(createSurface);
        if (retirementTimeout is { } timeout)
        {
            if (timeout <= TimeSpan.Zero || timeout == Timeout.InfiniteTimeSpan)
                throw new ArgumentOutOfRangeException(nameof(retirementTimeout), "A bounded retirement timeout must be positive and finite.");
            if (!requirePresentationFences)
                throw new ArgumentException("Bounded renderer retirement requires strict presentation fences.", nameof(retirementTimeout));
        }
        var renderer = new AppVulkanRenderer(drawGubbFrame, requirePresentationFences, retirementTimeout);
        try
        {
            renderer.InitializeInstance(platformSurfaceExtension);
            renderer._surface = createSurface(renderer._vk, renderer._instance);
            if (renderer._surface.Handle == 0)
                throw new InvalidOperationException("The native backend returned a null Vulkan surface.");
            renderer.InitializeDevice();
            return renderer;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"App Vulkan presenter startup failed: {error}");
            if (renderer._strictPresentationRetirement && renderer._device.Handle != 0 && IsDeviceLost(error))
                renderer._deviceLost = true;
            try { renderer.Dispose(); }
            catch (Exception cleanup)
            {
                Console.Error.WriteLine($"App Vulkan presenter startup cleanup also failed: {cleanup}");
                try { retainAfterStartupCleanupFailure?.Invoke(renderer); }
                catch (Exception notificationError)
                {
                    Console.Error.WriteLine($"App Vulkan presenter startup retention callback failed: {notificationError}");
                }
            }
            throw;
        }
    }

    internal bool TryDraw(uint width, uint height, double elapsedSeconds)
        => TryDrawCore(width, height, elapsedSeconds, null);

    internal bool TryDraw(GameWindowFrame frame, double elapsedSeconds)
    {
        ArgumentNullException.ThrowIfNull(frame);
        return TryDrawCore(frame.SurfaceExtent.Width, frame.SurfaceExtent.Height, elapsedSeconds, frame);
    }

    private bool TryDrawCore(uint width, uint height, double elapsedSeconds, GameWindowFrame? gameFrame)
    {
        CheckOwner();
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (width == 0 || height == 0)
            return false;
        if (_strictPresentationRetirement && !_presentFenceSupported)
            throw new InvalidOperationException("This Vulkan game-window mode requires swapchain-maintenance presentation fences.");

        try
        {
            if (_framePending)
            {
                Fence fence = _frameFence;
                Result waited = _vk.WaitForFences(_device, 1, &fence, true, WaitNanoseconds);
                if (waited == Result.Timeout)
                {
                    ReportDeferral("graphics-fence timeout", width, height);
                    return false;
                }
                Check(waited, "wait for previous frame");
                _framePending = false;
                if (_pendingChromeFrame is { } completedFrame)
                {
                    ReleaseChromeFrame(completedFrame, VulkanChromeFrameRelease.Completed);
                }
            }
            if (_pendingPresentFence.Handle != 0)
            {
                Fence fence = _pendingPresentFence;
                Result waited = _vk.WaitForFences(_device, 1, &fence, true, WaitNanoseconds);
                if (waited == Result.Timeout)
                {
                    ReportDeferral("presentation-fence timeout", width, height);
                    return false;
                }
                Check(waited, "wait for previous presentation");
                _pendingPresentFence = default;
            }

            if (_swapchain.Handle == 0 || _recreateRequested
                || width != _requestedWidth || height != _requestedHeight)
            {
                if (_swapchain.Handle != 0)
                    RetireSwapchain();
                DestroySwapchain();
                if (!CreateSwapchain(width, height))
                    return false;
                _requestedWidth = width;
                _requestedHeight = height;
                _recreateRequested = false;
            }

            VulkanChromeRecorder.Frame? chromeFrame = null;
            if (gameFrame is { } currentFrame)
            {
                if (currentFrame.SurfaceExtent.Width != _extent.Width || currentFrame.SurfaceExtent.Height != _extent.Height)
                {
                    _recreateRequested = true;
                    ReportDeferral("window and swapchain extents differ", width, height);
                    return false;
                }
                GameWindowPixelBounds content = currentFrame.ContentPixelBounds;
                if (content.X < 0 || content.Y < 0
                    || (ulong)(uint)content.X + content.Width > _extent.Width
                    || (ulong)(uint)content.Y + content.Height > _extent.Height)
                    throw new InvalidOperationException("The current game content bounds are outside the Vulkan swapchain extent.");
            }
            if (_drawGubbFrame)
            {
                if (gameFrame is null)
                    throw new InvalidOperationException("The Gubb-drawn Vulkan path requires a current GameWindowFrame.");
                chromeFrame = _chromeRecorder!.Prepare(gameFrame, _extent);
                _preparedChromeFrame = chromeFrame;
            }

            uint imageIndex = 0;
            Result acquired = _swapchainApi!.AcquireNextImage(_device, _swapchain,
                WaitNanoseconds, _acquireSemaphore, default, &imageIndex);
            if (acquired is Result.Timeout or Result.NotReady)
            {
                if (chromeFrame is not null)
                    ReleaseChromeFrame(chromeFrame, VulkanChromeFrameRelease.DiscardedBeforeSubmission);
                ReportDeferral($"acquire returned {acquired}", width, height);
                return false;
            }
            if (acquired == Result.ErrorOutOfDateKhr)
            {
                if (chromeFrame is not null)
                    ReleaseChromeFrame(chromeFrame, VulkanChromeFrameRelease.DiscardedBeforeSubmission);
                Console.WriteLine("App Vulkan acquisition found an out-of-date swapchain; retrying after recreation.");
                _recreateRequested = true;
                return false;
            }
            if (acquired is not (Result.Success or Result.SuboptimalKhr))
            {
                if (acquired == Result.ErrorDeviceLost)
                {
                    _deviceLost = true;
                    if (chromeFrame is not null)
                        ReleaseChromeFrame(chromeFrame, VulkanChromeFrameRelease.DeviceLost);
                }
                else
                {
                    _acquiredImageOutstanding = true;
                    if (chromeFrame is not null)
                        ReleaseChromeFrame(chromeFrame, VulkanChromeFrameRelease.DiscardedBeforeSubmission);
                }
                Check(acquired, "acquire swapchain image");
            }
            _acquiredImageOutstanding = true;

            try
            {
                RecordFrame(imageIndex, ClearColor(elapsedSeconds), gameFrame, chromeFrame);
            }
            catch (Exception error)
            {
                if (chromeFrame is not null)
                {
                    _ = _vk.ResetCommandBuffer(_commandBuffer, 0);
                    bool lost = IsDeviceLost(error);
                    _deviceLost |= lost;
                    ReleaseChromeFrame(chromeFrame, lost
                        ? VulkanChromeFrameRelease.DeviceLost
                        : VulkanChromeFrameRelease.DiscardedBeforeSubmission);
                }
                throw;
            }
            Fence frameFence = _frameFence;
            try { Check(_vk.ResetFences(_device, 1, &frameFence), "reset frame fence"); }
            catch (Exception error)
            {
                if (chromeFrame is not null)
                {
                    _ = _vk.ResetCommandBuffer(_commandBuffer, 0);
                    bool lost = IsDeviceLost(error);
                    _deviceLost |= lost;
                    ReleaseChromeFrame(chromeFrame, lost
                        ? VulkanChromeFrameRelease.DeviceLost
                        : VulkanChromeFrameRelease.DiscardedBeforeSubmission);
                }
                throw;
            }
            Semaphore acquire = _acquireSemaphore;
            Semaphore rendered = _presentSemaphores[imageIndex];
            PipelineStageFlags waitStage = PipelineStageFlags.ColorAttachmentOutputBit;
            CommandBuffer command = _commandBuffer;
            var submit = new SubmitInfo
            {
                SType = StructureType.SubmitInfo,
                WaitSemaphoreCount = 1,
                PWaitSemaphores = &acquire,
                PWaitDstStageMask = &waitStage,
                CommandBufferCount = 1,
                PCommandBuffers = &command,
                SignalSemaphoreCount = 1,
                PSignalSemaphores = &rendered
            };
            Result submitResult = _vk.QueueSubmit(_graphicsQueue, 1, &submit, _frameFence);
            if (submitResult != Result.Success)
            {
                _submissionOutcomeUncertain = submitResult != Result.ErrorDeviceLost;
                if (submitResult == Result.ErrorDeviceLost && chromeFrame is not null)
                    ReleaseChromeFrame(chromeFrame, VulkanChromeFrameRelease.DeviceLost);
                Check(submitResult, "submit clear frame");
            }
            _acquiredImageOutstanding = false;
            _renderedSemaphoreOutstanding = true;
            _framePending = true;
            _pendingChromeFrame = _preparedChromeFrame;
            _preparedChromeFrame = null;

            Fence presentFence = _presentFenceSupported ? _presentFences[imageIndex] : default;
            if (presentFence.Handle != 0)
                Check(_vk.ResetFences(_device, 1, &presentFence), "reset presentation fence");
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
            Result presented = _swapchainApi.QueuePresent(_presentQueue, &present);
            if (presented is Result.Success or Result.SuboptimalKhr
                or Result.ErrorOutOfDateKhr or Result.ErrorSurfaceLostKhr)
            {
                _pendingPresentFence = presentFence;
                _renderedSemaphoreOutstanding = false;
            }
            if (presented == Result.ErrorOutOfDateKhr)
            {
                Console.WriteLine("App Vulkan presentation found an out-of-date swapchain; retrying after recreation.");
                _recreateRequested = true;
                return false;
            }
            if (presented is not (Result.Success or Result.SuboptimalKhr))
            {
                _presentationOutcomeUncertain = presented != Result.ErrorDeviceLost
                    && presented != Result.ErrorOutOfDateKhr && presented != Result.ErrorSurfaceLostKhr;
                Check(presented, "present clear frame");
            }

            _recreateRequested = acquired == Result.SuboptimalKhr || presented == Result.SuboptimalKhr;
            if (!_presentationStarted)
            {
                _presentationStarted = true;
                Console.WriteLine($"App Vulkan presentation started: {_deviceDescription}; FIFO; extent {_extent.Width}x{_extent.Height}.");
            }
            ClearDeferral();
            return true;
        }
        catch (Exception error)
        {
            if (_strictPresentationRetirement && IsDeviceLost(error))
            {
                _deviceLost = true;
                if (_pendingChromeFrame is { } lostFrame)
                {
                    ReleaseChromeFrame(lostFrame, VulkanChromeFrameRelease.DeviceLost);
                    _framePending = false;
                }
            }
            Console.Error.WriteLine($"App Vulkan frame failed ({_deviceDescription}, requested {width}x{height}, extent {_extent.Width}x{_extent.Height}): {error}");
            throw;
        }
    }

    private void ReportDeferral(string reason, uint requestedWidth, uint requestedHeight)
    {
        long now = Stopwatch.GetTimestamp();
        _deferralStartedAt = _deferralStartedAt == 0 ? now : _deferralStartedAt;
        _deferralReason = reason;
        long deferredTicks = now - _deferralStartedAt;
        long oneSecond = Stopwatch.Frequency;
        if (deferredTicks < oneSecond
            || (_sustainedDeferralLogged && now - _lastDeferralLogAt < 5 * Stopwatch.Frequency))
            return;

        _sustainedDeferralLogged = true;
        _lastDeferralLogAt = now;
        Console.Error.WriteLine($"App Vulkan presentation deferred: {reason}; requested {requestedWidth}x{requestedHeight}, "
            + $"actual {_extent.Width}x{_extent.Height}; no successful present for {deferredTicks / (double)Stopwatch.Frequency:F1}s.");
    }

    private void ClearDeferral()
    {
        if (_sustainedDeferralLogged)
            Console.WriteLine($"App Vulkan presentation resumed after sustained deferral ({_deferralReason}); "
                + $"extent {_extent.Width}x{_extent.Height}.");
        _sustainedDeferralLogged = false;
        _deferralStartedAt = 0;
        _lastDeferralLogAt = 0;
        _deferralReason = null;
    }

    private void InitializeInstance(string platformSurfaceExtension)
    {
        uint count = 0;
        Check(_vk.EnumerateInstanceExtensionProperties((byte*)null, &count, null), "count instance extensions");
        var extensions = new ExtensionProperties[count];
        fixed (ExtensionProperties* data = extensions)
            Check(_vk.EnumerateInstanceExtensionProperties((byte*)null, &count, data), "enumerate instance extensions");
        HashSet<string> available = ExtensionNames(extensions);
        var required = new List<string> { KhrSurface.ExtensionName, platformSurfaceExtension };
        foreach (string name in required)
            if (!available.Contains(name))
                throw new InvalidOperationException($"Required Vulkan instance extension {name} is unavailable.");
        bool properties2 = available.Contains(KhrGetPhysicalDeviceProperties2.ExtensionName);
        if (properties2)
            required.Add(KhrGetPhysicalDeviceProperties2.ExtensionName);
        _surfaceMaintenanceAvailable = properties2
            && available.Contains("VK_EXT_surface_maintenance1")
            && available.Contains("VK_KHR_get_surface_capabilities2");
        if (_surfaceMaintenanceAvailable)
        {
            required.Add("VK_EXT_surface_maintenance1");
            required.Add("VK_KHR_get_surface_capabilities2");
        }
        using var names = new Utf8Names(required);
        using var appName = new Utf8Names(["Gubb app clear sample"]);
        var app = new ApplicationInfo
        {
            SType = StructureType.ApplicationInfo,
            PApplicationName = appName.Pointer[0],
            ApplicationVersion = 1,
            PEngineName = appName.Pointer[0],
            EngineVersion = 1,
            ApiVersion = Vk.Version10
        };
        var create = new InstanceCreateInfo
        {
            SType = StructureType.InstanceCreateInfo,
            PApplicationInfo = &app,
            EnabledExtensionCount = (uint)names.Count,
            PpEnabledExtensionNames = names.Pointer
        };
        Check(_vk.CreateInstance(&create, null, out _instance), "create instance");
        if (!_vk.TryGetInstanceExtension(_instance, out _surfaceApi))
            throw new InvalidOperationException("Vulkan KHR surface entry points could not be loaded.");
        if (properties2 && !_vk.TryGetInstanceExtension(_instance, out _propertiesApi))
            throw new InvalidOperationException("Vulkan physical-device properties2 entry points could not be loaded.");
        Console.WriteLine($"App Vulkan instance: API 1.0; enabled extensions {string.Join(", ", required)}.");
    }

    private void InitializeDevice()
    {
        uint count = 0;
        Check(_vk.EnumeratePhysicalDevices(_instance, &count, null), "count physical devices");
        if (count == 0)
            throw new InvalidOperationException("No Vulkan physical device is exposed by the loader.");
        var devices = new PhysicalDevice[count];
        fixed (PhysicalDevice* data = devices)
            Check(_vk.EnumeratePhysicalDevices(_instance, &count, data), "enumerate physical devices");

        foreach (PhysicalDevice candidate in devices)
        {
            _vk.GetPhysicalDeviceProperties(candidate, out PhysicalDeviceProperties properties);
            uint extensionCount = 0;
            Check(_vk.EnumerateDeviceExtensionProperties(candidate, (byte*)null, &extensionCount, null), "count device extensions");
            var extensions = new ExtensionProperties[extensionCount];
            fixed (ExtensionProperties* data = extensions)
                Check(_vk.EnumerateDeviceExtensionProperties(candidate, (byte*)null, &extensionCount, data), "enumerate device extensions");
            HashSet<string> available = ExtensionNames(extensions);
            if (!available.Contains(KhrSwapchain.ExtensionName))
                continue;
            if (_strictPresentationRetirement && !SupportsPresentFences(candidate, available))
                continue;

            uint familyCount = 0;
            _vk.GetPhysicalDeviceQueueFamilyProperties(candidate, &familyCount, null);
            var families = new QueueFamilyProperties[familyCount];
            fixed (QueueFamilyProperties* data = families)
                _vk.GetPhysicalDeviceQueueFamilyProperties(candidate, &familyCount, data);
            uint graphics = uint.MaxValue;
            uint presentation = uint.MaxValue;
            for (uint index = 0; index < familyCount; index++)
            {
                if (families[index].QueueCount == 0)
                    continue;
                Check(_surfaceApi!.GetPhysicalDeviceSurfaceSupport(candidate, index, _surface, out Bool32 canPresent), "query surface presentation support");
                bool canDraw = (families[index].QueueFlags & QueueFlags.GraphicsBit) != 0;
                if (canDraw && canPresent)
                {
                    graphics = presentation = index;
                    break;
                }
                if (canDraw && graphics == uint.MaxValue) graphics = index;
                if (canPresent && presentation == uint.MaxValue) presentation = index;
            }
            if (graphics == uint.MaxValue || presentation == uint.MaxValue)
                continue;
            _physicalDevice = candidate;
            _graphicsFamily = graphics;
            _presentFamily = presentation;
            string deviceName = Marshal.PtrToStringUTF8((nint)properties.DeviceName) ?? "unnamed device";
            _deviceDescription = $"{deviceName}; type {properties.DeviceType}; vendor 0x{properties.VendorID:X}; "
                + $"device 0x{properties.DeviceID:X}; device API {VersionText(properties.ApiVersion)}; "
                + $"driverVersion 0x{properties.DriverVersion:X}";
            if (!HasFifoMode())
                continue;
            CreateDevice(available);
            return;
        }
        throw new InvalidOperationException(_strictPresentationRetirement
            ? "No Vulkan device has graphics/presentation queues, FIFO swapchain support and swapchain-maintenance presentation fences required by this game-window mode."
            : "No Vulkan device has a graphics/presentation queue and VK_KHR_swapchain with FIFO support.");
    }

    private bool SupportsPresentFences(PhysicalDevice candidate, HashSet<string> availableExtensions)
    {
        if (!_surfaceMaintenanceAvailable
            || !availableExtensions.Contains("VK_EXT_swapchain_maintenance1")
            || _propertiesApi is null)
            return false;
        var maintenance = new PhysicalDeviceSwapchainMaintenance1FeaturesEXT
        {
            SType = StructureType.PhysicalDeviceSwapchainMaintenance1FeaturesExt
        };
        var query = new PhysicalDeviceFeatures2
        {
            SType = StructureType.PhysicalDeviceFeatures2,
            PNext = &maintenance
        };
        _propertiesApi.GetPhysicalDeviceFeatures2(candidate, &query);
        return maintenance.SwapchainMaintenance1;
    }

    private bool HasFifoMode()
    {
        uint count = 0;
        Check(_surfaceApi!.GetPhysicalDeviceSurfacePresentModes(_physicalDevice, _surface, &count, null), "count presentation modes");
        var modes = new PresentModeKHR[count];
        fixed (PresentModeKHR* data = modes)
            Check(_surfaceApi.GetPhysicalDeviceSurfacePresentModes(_physicalDevice, _surface, &count, data), "read presentation modes");
        return modes.Contains(PresentModeKHR.FifoKhr);
    }

    private void CreateDevice(HashSet<string> availableExtensions)
    {
        var deviceExtensions = new List<string> { KhrSwapchain.ExtensionName };
        var maintenance = new PhysicalDeviceSwapchainMaintenance1FeaturesEXT
        {
            SType = StructureType.PhysicalDeviceSwapchainMaintenance1FeaturesExt
        };
        bool hasMaintenance = _surfaceMaintenanceAvailable
            && availableExtensions.Contains("VK_EXT_swapchain_maintenance1");
        if (hasMaintenance)
        {
            var featureQuery = new PhysicalDeviceFeatures2
            {
                SType = StructureType.PhysicalDeviceFeatures2,
                PNext = &maintenance
            };
            _propertiesApi?.GetPhysicalDeviceFeatures2(_physicalDevice, &featureQuery);
            _presentFenceSupported = _propertiesApi is not null && maintenance.SwapchainMaintenance1;
            if (_presentFenceSupported)
                deviceExtensions.Add("VK_EXT_swapchain_maintenance1");
        }
        using var names = new Utf8Names(deviceExtensions);
        float priority = 1f;
        DeviceQueueCreateInfo* queues = stackalloc DeviceQueueCreateInfo[2];
        queues[0] = new DeviceQueueCreateInfo
        {
            SType = StructureType.DeviceQueueCreateInfo,
            QueueFamilyIndex = _graphicsFamily,
            QueueCount = 1,
            PQueuePriorities = &priority
        };
        queues[1] = queues[0];
        queues[1].QueueFamilyIndex = _presentFamily;
        var create = new DeviceCreateInfo
        {
            SType = StructureType.DeviceCreateInfo,
            PNext = _presentFenceSupported ? &maintenance : null,
            QueueCreateInfoCount = _graphicsFamily == _presentFamily ? 1u : 2u,
            PQueueCreateInfos = queues,
            EnabledExtensionCount = (uint)names.Count,
            PpEnabledExtensionNames = names.Pointer
        };
        Check(_vk.CreateDevice(_physicalDevice, &create, null, out _device), "create device");
        if (!_vk.TryGetDeviceExtension(_instance, _device, out _swapchainApi))
            throw new InvalidOperationException("Vulkan KHR swapchain entry points could not be loaded.");
        _vk.GetDeviceQueue(_device, _graphicsFamily, 0, out _graphicsQueue);
        _vk.GetDeviceQueue(_device, _presentFamily, 0, out _presentQueue);
        var pool = new CommandPoolCreateInfo
        {
            SType = StructureType.CommandPoolCreateInfo,
            Flags = CommandPoolCreateFlags.ResetCommandBufferBit,
            QueueFamilyIndex = _graphicsFamily
        };
        Check(_vk.CreateCommandPool(_device, &pool, null, out _commandPool), "create command pool");
        var allocation = new CommandBufferAllocateInfo
        {
            SType = StructureType.CommandBufferAllocateInfo,
            CommandPool = _commandPool,
            Level = CommandBufferLevel.Primary,
            CommandBufferCount = 1
        };
        Check(_vk.AllocateCommandBuffers(_device, &allocation, out _commandBuffer), "allocate command buffer");
        var fence = new FenceCreateInfo { SType = StructureType.FenceCreateInfo, Flags = FenceCreateFlags.SignaledBit };
        Check(_vk.CreateFence(_device, &fence, null, out _frameFence), "create frame fence");
        var semaphore = new SemaphoreCreateInfo { SType = StructureType.SemaphoreCreateInfo };
        Check(_vk.CreateSemaphore(_device, &semaphore, null, out _acquireSemaphore), "create acquire semaphore");
        Console.WriteLine($"App Vulkan device: {_deviceDescription}; graphics queue {_graphicsFamily}, present queue {_presentFamily}; "
            + (_presentFenceSupported ? "swapchain maintenance present fences enabled." : "present fences unavailable; swapchain retirement uses device idle."));
    }

    private bool CreateSwapchain(uint width, uint height)
    {
        Check(_surfaceApi!.GetPhysicalDeviceSurfaceCapabilities(_physicalDevice, _surface, out SurfaceCapabilitiesKHR capabilities), "read surface capabilities");
        _extent = capabilities.CurrentExtent.Width != uint.MaxValue
            ? capabilities.CurrentExtent
            : new Extent2D(Math.Clamp(width, capabilities.MinImageExtent.Width, capabilities.MaxImageExtent.Width),
                Math.Clamp(height, capabilities.MinImageExtent.Height, capabilities.MaxImageExtent.Height));
        if (_extent.Width == 0 || _extent.Height == 0)
            return false;
        if ((capabilities.SupportedUsageFlags & ImageUsageFlags.ColorAttachmentBit) == 0)
            throw new InvalidOperationException("The swapchain images cannot be used as colour attachments.");
        uint formatCount = 0;
        Check(_surfaceApi.GetPhysicalDeviceSurfaceFormats(_physicalDevice, _surface, &formatCount, null), "count surface formats");
        var formats = new SurfaceFormatKHR[formatCount];
        fixed (SurfaceFormatKHR* data = formats)
            Check(_surfaceApi.GetPhysicalDeviceSurfaceFormats(_physicalDevice, _surface, &formatCount, data), "read surface formats");
        if (formats.Length == 0)
            throw new InvalidOperationException("The native surface has no supported Vulkan formats.");
        SurfaceFormatKHR format = formats[0];
        if (formats.Length == 1 && format.Format == Format.Undefined)
            format.Format = Format.B8G8R8A8Unorm;
        else
            foreach (SurfaceFormatKHR candidate in formats)
                if (candidate.Format == Format.B8G8R8A8Unorm && candidate.ColorSpace == ColorSpaceKHR.SpaceSrgbNonlinearKhr)
                {
                    format = candidate;
                    break;
                }
        uint imageCount = capabilities.MinImageCount + 1;
        if (capabilities.MaxImageCount > 0)
            imageCount = Math.Min(imageCount, capabilities.MaxImageCount);
        CompositeAlphaFlagsKHR alpha = CompositeAlphaFlagsKHR.OpaqueBitKhr;
        if ((capabilities.SupportedCompositeAlpha & alpha) == 0)
        {
            uint supported = (uint)capabilities.SupportedCompositeAlpha;
            alpha = (CompositeAlphaFlagsKHR)(supported & (~supported + 1));
        }
        uint* families = stackalloc uint[2] { _graphicsFamily, _presentFamily };
        bool concurrent = _graphicsFamily != _presentFamily;
        var create = new SwapchainCreateInfoKHR
        {
            SType = StructureType.SwapchainCreateInfoKhr,
            Surface = _surface,
            MinImageCount = imageCount,
            ImageFormat = format.Format,
            ImageColorSpace = format.ColorSpace,
            ImageExtent = _extent,
            ImageArrayLayers = 1,
            ImageUsage = ImageUsageFlags.ColorAttachmentBit,
            ImageSharingMode = concurrent ? SharingMode.Concurrent : SharingMode.Exclusive,
            QueueFamilyIndexCount = concurrent ? 2u : 0u,
            PQueueFamilyIndices = concurrent ? families : null,
            PreTransform = capabilities.CurrentTransform,
            CompositeAlpha = alpha,
            PresentMode = PresentModeKHR.FifoKhr,
            Clipped = true
        };
        Check(_swapchainApi!.CreateSwapchain(_device, &create, null, out _swapchain), "create swapchain");
        uint count = 0;
        Check(_swapchainApi.GetSwapchainImages(_device, _swapchain, &count, null), "count swapchain images");
        var images = new Image[count];
        fixed (Image* data = images)
            Check(_swapchainApi.GetSwapchainImages(_device, _swapchain, &count, data), "get swapchain images");
        CreateRenderPass(format.Format);
        _views = new ImageView[count];
        _framebuffers = new Framebuffer[count];
        _presentSemaphores = new Semaphore[count];
        _presentFences = _presentFenceSupported ? new Fence[count] : [];
        for (int index = 0; index < images.Length; index++)
        {
            var viewInfo = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = images[index],
                ViewType = ImageViewType.Type2D,
                Format = format.Format,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };
            Check(_vk.CreateImageView(_device, &viewInfo, null, out _views[index]), "create swapchain image view");
            ImageView attachment = _views[index];
            var framebufferInfo = new FramebufferCreateInfo
            {
                SType = StructureType.FramebufferCreateInfo,
                RenderPass = _renderPass,
                AttachmentCount = 1,
                PAttachments = &attachment,
                Width = _extent.Width,
                Height = _extent.Height,
                Layers = 1
            };
            Check(_vk.CreateFramebuffer(_device, &framebufferInfo, null, out _framebuffers[index]), "create framebuffer");
            var semaphoreInfo = new SemaphoreCreateInfo { SType = StructureType.SemaphoreCreateInfo };
            Check(_vk.CreateSemaphore(_device, &semaphoreInfo, null, out _presentSemaphores[index]), "create per-image presentation semaphore");
            if (_presentFenceSupported)
            {
                var fenceInfo = new FenceCreateInfo { SType = StructureType.FenceCreateInfo };
                Check(_vk.CreateFence(_device, &fenceInfo, null, out _presentFences[index]), "create per-image presentation fence");
            }
        }
        Console.WriteLine($"App Vulkan swapchain: requested {width}x{height}, actual {_extent.Width}x{_extent.Height}; format {format.Format}, "
            + $"colour space {format.ColorSpace}, FIFO, {count} images, composite alpha {alpha}.");
        return true;
    }

    private void CreateRenderPass(Format format)
    {
        var attachment = new AttachmentDescription
        {
            Format = format,
            Samples = SampleCountFlags.Count1Bit,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            StencilLoadOp = AttachmentLoadOp.DontCare,
            StencilStoreOp = AttachmentStoreOp.DontCare,
            InitialLayout = ImageLayout.Undefined,
            FinalLayout = ImageLayout.PresentSrcKhr
        };
        var reference = new AttachmentReference(0, ImageLayout.ColorAttachmentOptimal);
        var subpass = new SubpassDescription
        {
            PipelineBindPoint = PipelineBindPoint.Graphics,
            ColorAttachmentCount = 1,
            PColorAttachments = &reference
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
        Check(_vk.CreateRenderPass(_device, &create, null, out _renderPass), "create clear render pass");
        if (_drawGubbFrame)
            _chromeRecorder = VulkanChromeRecorder.Create(_vk, _physicalDevice, _device, _renderPass, format);
    }

    private void RecordFrame(uint imageIndex, ClearColorValue color, GameWindowFrame? gameFrame,
        VulkanChromeRecorder.Frame? chromeFrame)
    {
        Check(_vk.ResetCommandBuffer(_commandBuffer, 0), "reset frame command buffer");
        var begin = new CommandBufferBeginInfo
        {
            SType = StructureType.CommandBufferBeginInfo,
            Flags = CommandBufferUsageFlags.OneTimeSubmitBit
        };
        Check(_vk.BeginCommandBuffer(_commandBuffer, &begin), "begin frame commands");
        if (chromeFrame is not null)
            _chromeRecorder!.RecordUploads(_commandBuffer, chromeFrame);
        var clear = new ClearValue
        {
            Color = gameFrame is null ? color : new ClearColorValue(0.10f, 0.12f, 0.16f, 1f)
        };
        var pass = new RenderPassBeginInfo
        {
            SType = StructureType.RenderPassBeginInfo,
            RenderPass = _renderPass,
            Framebuffer = _framebuffers[imageIndex],
            RenderArea = new Rect2D(default, _extent),
            ClearValueCount = 1,
            PClearValues = &clear
        };
        _vk.CmdBeginRenderPass(_commandBuffer, &pass, SubpassContents.Inline);
        if (gameFrame is not null)
        {
            GameWindowPixelBounds content = gameFrame.ContentPixelBounds;
            if (content.Width > 0 && content.Height > 0)
            {
                var attachment = new ClearAttachment
                {
                    AspectMask = ImageAspectFlags.ColorBit,
                    ColorAttachment = 0,
                    ClearValue = new ClearValue { Color = color }
                };
                var area = new ClearRect
                {
                    Rect = new Rect2D(new Offset2D(content.X, content.Y), new Extent2D(content.Width, content.Height)),
                    BaseArrayLayer = 0,
                    LayerCount = 1
                };
                _vk.CmdClearAttachments(_commandBuffer, 1, &attachment, 1, &area);
            }
            if (chromeFrame is not null)
                _chromeRecorder!.Record(_commandBuffer, chromeFrame);
        }
        _vk.CmdEndRenderPass(_commandBuffer);
        Check(_vk.EndCommandBuffer(_commandBuffer), "end frame commands");
    }

    private static ClearColorValue ClearColor(double elapsedSeconds)
    {
        double time = double.IsFinite(elapsedSeconds) ? elapsedSeconds : 0;
        float red = (float)(0.5 + 0.35 * Math.Sin(time * 0.7));
        float green = (float)(0.5 + 0.35 * Math.Sin(time * 0.9 + 2.1));
        float blue = (float)(0.5 + 0.35 * Math.Sin(time * 0.6 + 4.2));
        return new ClearColorValue(red, green, blue, 1f);
    }

    private void RetireSwapchain()
    {
        if (_presentFenceSupported)
            return;
        // Core Vulkan cannot provide a bounded presentation-completion wait.
        Check(_vk.DeviceWaitIdle(_device), "wait for device during swapchain retirement");
    }

    private void DestroySwapchain()
    {
        _chromeRecorder?.Dispose();
        _chromeRecorder = null;
        foreach (Framebuffer item in _framebuffers)
            if (item.Handle != 0) _vk.DestroyFramebuffer(_device, item, null);
        _framebuffers = [];
        foreach (ImageView item in _views)
            if (item.Handle != 0) _vk.DestroyImageView(_device, item, null);
        _views = [];
        foreach (Semaphore item in _presentSemaphores)
            if (item.Handle != 0) _vk.DestroySemaphore(_device, item, null);
        _presentSemaphores = [];
        foreach (Fence item in _presentFences)
            if (item.Handle != 0) _vk.DestroyFence(_device, item, null);
        _presentFences = [];
        if (_renderPass.Handle != 0) _vk.DestroyRenderPass(_device, _renderPass, null);
        _renderPass = default;
        if (_swapchain.Handle != 0) _swapchainApi!.DestroySwapchain(_device, _swapchain, null);
        _swapchain = default;
        _pendingPresentFence = default;
    }

    private void ReleaseChromeFrame(VulkanChromeRecorder.Frame frame, VulkanChromeFrameRelease reason)
    {
        _chromeRecorder!.ReleaseFrame(frame, reason);
        _preparedChromeFrame = null;
        _pendingChromeFrame = null;
    }

    public void Dispose()
    {
        CheckOwner();
        if (_retirementTimeout is not null)
        {
            if (_boundedDisposeFailure is { } priorFailure)
                throw priorFailure;
            if (_boundedDisposeSucceeded)
                return;
            if (_boundedDisposeAttempted)
                throw new InvalidOperationException("Bounded App Vulkan retirement did not reach a cached terminal result.");
            _boundedDisposeAttempted = true;
            _retirementDeadline = Stopwatch.GetTimestamp() + (long)(_retirementTimeout.Value.TotalSeconds * Stopwatch.Frequency);
            try
            {
                DisposeCore();
                _boundedDisposeSucceeded = true;
            }
            catch (Exception error)
            {
                _boundedDisposeFailure = error;
                throw;
            }
            return;
        }
        DisposeCore();
    }

    private void DisposeCore()
    {
        if (_disposed)
            return;
        _disposed = true;
        var errors = new List<Exception>();
        if (_device.Handle != 0)
        {
            bool deviceLost = _deviceLost;
            bool teardownSafe = true;
            if (_strictPresentationRetirement && _framePending && !deviceLost)
            {
                Fence frameFence = _frameFence;
                Result waited = WaitForRetirementFence(frameFence, "wait for graphics during cleanup");
                if (waited == Result.Success)
                {
                    _framePending = false;
                    if (_pendingChromeFrame is { } completedFrame)
                    {
                        ReleaseChromeFrame(completedFrame, VulkanChromeFrameRelease.Completed);
                    }
                }
                else
                {
                    errors.Add(new VulkanFailure(waited, "wait for graphics during cleanup"));
                    deviceLost = waited == Result.ErrorDeviceLost;
                    teardownSafe = false;
                }
            }
            if (_strictPresentationRetirement && (deviceLost || !teardownSafe || _acquiredImageOutstanding
                || _preparedChromeFrame is not null || _renderedSemaphoreOutstanding
                || _submissionOutcomeUncertain || _presentationOutcomeUncertain))
            {
                if (deviceLost)
                {
                    if (_pendingChromeFrame is { } lostFrame)
                        ReleaseChromeFrame(lostFrame, VulkanChromeFrameRelease.DeviceLost);
                    else if (_preparedChromeFrame is { } preparedLostFrame)
                        ReleaseChromeFrame(preparedLostFrame, VulkanChromeFrameRelease.DeviceLost);
                }
                var failure = new AggregateException("App Vulkan game-window cleanup could not prove that the acquired and submitted work was retired.", errors);
                Console.Error.WriteLine(failure);
                throw failure;
            }
            if (_drawGubbFrame)
            {
                try
                {
                    _chromeRecorder?.Dispose();
                    _chromeRecorder = null;
                }
                catch (Exception error)
                {
                    throw new AggregateException("App Vulkan Gubb recorder cleanup failed; retaining its parent Vulkan objects and native window.", error);
                }
            }
            if (_pendingPresentFence.Handle != 0 && !deviceLost)
            {
                Fence fence = _pendingPresentFence;
                Result waited = WaitForRetirementFence(fence, "wait for pending presentation during cleanup");
                if (waited != Result.Success)
                {
                    errors.Add(new VulkanFailure(waited, "wait for pending presentation during cleanup"));
                    deviceLost = waited == Result.ErrorDeviceLost;
                    teardownSafe = false;
                }
            }
            if (!deviceLost && _retirementTimeout is null)
            {
                Result idle = _vk.DeviceWaitIdle(_device);
                if (idle != Result.Success)
                {
                    errors.Add(new VulkanFailure(idle, "wait for device during cleanup"));
                    deviceLost = idle == Result.ErrorDeviceLost;
                    teardownSafe = false;
                }
            }
            if (_strictPresentationRetirement && (deviceLost || !teardownSafe))
            {
                var failure = new AggregateException("App Vulkan game-window cleanup could not prove that the acquired and submitted work was retired.", errors);
                Console.Error.WriteLine(failure);
                throw failure;
            }
            if (_framePending && teardownSafe)
            {
                _framePending = false;
                if (_pendingChromeFrame is { } completedFrame)
                {
                    ReleaseChromeFrame(completedFrame, VulkanChromeFrameRelease.Completed);
                }
            }
            try { DestroySwapchain(); }
            catch (Exception error)
            {
                if (_strictPresentationRetirement)
                    throw new AggregateException("App Vulkan swapchain cleanup failed; retaining its parent Vulkan objects and native window.", error);
                errors.Add(error);
            }
            if (_acquireSemaphore.Handle != 0) _vk.DestroySemaphore(_device, _acquireSemaphore, null);
            if (_frameFence.Handle != 0) _vk.DestroyFence(_device, _frameFence, null);
            if (_commandPool.Handle != 0) _vk.DestroyCommandPool(_device, _commandPool, null);
            _acquireSemaphore = default;
            _frameFence = default;
            _commandPool = default;
            _commandBuffer = default;
            _vk.DestroyDevice(_device, null);
            _device = default;
        }
        _swapchainApi?.Dispose();
        try
        {
            if (_surface.Handle != 0 && _surfaceApi is not null)
                _surfaceApi.DestroySurface(_instance, _surface, null);
        }
        catch (Exception error)
        {
            if (_strictPresentationRetirement)
                throw new AggregateException("App Vulkan surface cleanup failed; retaining its parent Vulkan objects and native window.", error);
            errors.Add(error);
        }
        _surface = default;
        _surfaceApi?.Dispose();
        _propertiesApi?.Dispose();
        if (_instance.Handle != 0) _vk.DestroyInstance(_instance, null);
        _instance = default;
        _vk.Dispose();
        if (errors.Count != 0)
        {
            var failure = new AggregateException("App Vulkan presenter cleanup failed.", errors);
            Console.Error.WriteLine(failure);
            throw failure;
        }
    }

    private Result WaitForRetirementFence(Fence fence, string operation)
    {
        if (_retirementTimeout is null)
        {
            Result waited;
            do { waited = _vk.WaitForFences(_device, 1, &fence, true, ulong.MaxValue); }
            while (waited == Result.Timeout);
            return waited;
        }

        long remainingTicks = _retirementDeadline - Stopwatch.GetTimestamp();
        if (remainingTicks <= 0)
            throw new TimeoutException($"App Vulkan retirement timed out while attempting to {operation}.");
        ulong remainingNanoseconds = (ulong)Math.Max(1d, remainingTicks * (1_000_000_000d / Stopwatch.Frequency));
        Result result = _vk.WaitForFences(_device, 1, &fence, true, remainingNanoseconds);
        if (result == Result.Timeout)
            throw new TimeoutException($"App Vulkan retirement timed out while attempting to {operation}.");
        return result;
    }

    private static HashSet<string> ExtensionNames(ExtensionProperties[] properties)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (ExtensionProperties property in properties)
        {
            string? name = Marshal.PtrToStringUTF8((nint)property.ExtensionName);
            if (name is not null) result.Add(name);
        }
        return result;
    }

    private static void Check(Result result, string operation)
    {
        if (result != Result.Success)
            throw new VulkanFailure(result, operation);
    }

    private static string VersionText(uint version) =>
        $"{version >> 22}.{(version >> 12) & 0x3FF}.{version & 0xFFF}";

    private void CheckOwner()
    {
        if (Environment.CurrentManagedThreadId != _ownerThread)
            throw new InvalidOperationException("App Vulkan frame and lifetime operations must run on the native UI thread.");
    }

    private static bool IsDeviceLost(Exception? error) => error switch
    {
        VulkanFailure failure => failure.Result == Result.ErrorDeviceLost,
        AggregateException aggregate => aggregate.InnerExceptions.Any(IsDeviceLost),
        _ => error?.InnerException is { } inner && IsDeviceLost(inner)
    };

    private sealed class Utf8Names : IDisposable
    {
        internal int Count { get; }
        internal byte** Pointer { get; }

        internal Utf8Names(IReadOnlyList<string> names)
        {
            Count = names.Count;
            Pointer = (byte**)Marshal.AllocHGlobal(Count * IntPtr.Size);
            for (int index = 0; index < Count; index++)
                Pointer[index] = (byte*)Marshal.StringToCoTaskMemUTF8(names[index]);
        }

        public void Dispose()
        {
            for (int index = 0; index < Count; index++)
                Marshal.FreeCoTaskMem((nint)Pointer[index]);
            Marshal.FreeHGlobal((nint)Pointer);
        }
    }

    private sealed class VulkanFailure(Result result, string operation)
        : InvalidOperationException($"App Vulkan {operation} failed: {result} ({(int)result}).")
    {
        internal Result Result { get; } = result;
    }
}
