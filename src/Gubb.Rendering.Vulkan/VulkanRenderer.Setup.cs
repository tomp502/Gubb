using System.Runtime.InteropServices;
using Silk.NET.Core;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using Semaphore = Silk.NET.Vulkan.Semaphore;

namespace Gubb.Rendering.Vulkan;

internal sealed unsafe partial class VulkanRenderer
{
    private void InitializeInstance(string platformSurfaceExtension)
    {
        uint count = 0;
        Check(_vk.EnumerateInstanceExtensionProperties((byte*)null, &count, null), "count instance extensions");
        ExtensionProperties[] extensions = ReadEnumeration(count,
            (uint* actualCount, ExtensionProperties* values) =>
                _vk.EnumerateInstanceExtensionProperties((byte*)null, actualCount, values),
            "enumerate instance extensions");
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
        using var applicationName = new Utf8Names(["Gubb rectangle proof"]);
        var app = new ApplicationInfo
        {
            SType = StructureType.ApplicationInfo,
            PApplicationName = applicationName.Pointer[0],
            ApplicationVersion = 1,
            PEngineName = applicationName.Pointer[0],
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
        Console.WriteLine($"Vulkan instance: API 1.0; native surface {platformSurfaceExtension}.");
    }

    private void FindCandidates()
    {
        uint count = 0;
        Check(_vk.EnumeratePhysicalDevices(_instance, &count, null), "count physical devices");
        if (count == 0)
            throw new InvalidOperationException("No installed Vulkan physical device is exposed by the loader.");
        PhysicalDevice[] devices = ReadEnumeration(count,
            (uint* actualCount, PhysicalDevice* values) => _vk.EnumeratePhysicalDevices(_instance, actualCount, values),
            "enumerate physical devices");
        _candidates = devices.OrderBy(device =>
        {
            _vk.GetPhysicalDeviceProperties(device, out PhysicalDeviceProperties properties);
            return properties.DeviceType switch
            {
                PhysicalDeviceType.DiscreteGpu => 0,
                PhysicalDeviceType.IntegratedGpu => 1,
                PhysicalDeviceType.VirtualGpu => 2,
                PhysicalDeviceType.Cpu => 4,
                _ => 3
            };
        }).ToArray();
        bool hasCpu = false;
        foreach (PhysicalDevice device in _candidates)
        {
            _vk.GetPhysicalDeviceProperties(device, out PhysicalDeviceProperties properties);
            hasCpu |= properties.DeviceType == PhysicalDeviceType.Cpu;
        }
        if (!hasCpu)
            Console.WriteLine("Installed software Vulkan backup is unavailable: no CPU Vulkan device was enumerated.");
    }

    private void StartNextCandidate()
    {
        Exception? lastError = null;
        bool onlyHostedFenceRejections = (_hostedRegistration is not null || _canvasRegistration is not null) && _nextCandidate == 0;
        NotSupportedException? lastFenceRejection = null;
        while (_nextCandidate < _candidates.Length)
        {
            _physicalDevice = _candidates[_nextCandidate++];
            _vk.GetPhysicalDeviceProperties(_physicalDevice, out PhysicalDeviceProperties properties);
            string name = Marshal.PtrToStringUTF8((nint)properties.DeviceName) ?? "unnamed device";
            _deviceDescription = $"{name}; type {properties.DeviceType}; vendor 0x{properties.VendorID:X}; "
                + $"device 0x{properties.DeviceID:X}; driverVersion 0x{properties.DriverVersion:X}; "
                + $"device API {VersionText(properties.ApiVersion)}";
            Console.WriteLine($"Vulkan startup candidate {_nextCandidate}/{_candidates.Length}: {_deviceDescription}.");
            if (properties.DeviceType == PhysicalDeviceType.Cpu)
                Console.WriteLine("Trying the already-installed software Vulkan startup backup.");
            try
            {
                InitializeDevice(properties);
                if (_roundedFrameRequested && !_supportsTransparentFrameCorners)
                    Console.WriteLine("Vulkan transparent Gubb frame corners are unavailable; the Wayland window will use square opaque corners.");
                return;
            }
            catch (Exception error)
            {
                lastError = error;
                Console.Error.WriteLine($"Vulkan startup candidate failed ({_deviceDescription}): {error}");
                Exception? cleanup;
                try { cleanup = DisposeDevice(); }
                catch (Exception cleanupError)
                {
                    _retainParents = true;
                    _retainedError = cleanupError;
                    _failureObserved = true;
                    throw new AggregateException("Vulkan startup candidate and cleanup both failed; dependent resources remain retained.", error, cleanupError);
                }
                if (cleanup is not null)
                {
                    Console.Error.WriteLine($"Vulkan candidate cleanup also failed: {cleanup}");
                    lastError = new AggregateException(error, cleanup);
                    if (_hostedCallbackFailed || _canvasFailureObserved)
                    {
                        _failureObserved = true;
                        throw lastError;
                    }
                    if (_completionUnknown || _retainParents) throw lastError;
                }
                if (_hostedRegistration is not null || _canvasRegistration is not null)
                {
                    if (error is HostedPresentationFenceUnavailableException && cleanup is null)
                        lastFenceRejection = (NotSupportedException)error;
                    else
                        onlyHostedFenceRejections = false;
                }
                if (_hostedCallbackFailed || _canvasFailureObserved) { _failureObserved = true; throw lastError; }
            }
        }
        _failureObserved = true;
        if (onlyHostedFenceRejections && lastFenceRejection is not null)
            throw new NotSupportedException(
                "No installed Vulkan candidate meets the hosted presentation-fence requirement (VK_EXT_swapchain_maintenance1 with swapchainMaintenance1 enabled).",
                lastFenceRejection);
        string failureMessage = _hostedRegistration is not null
            ? "No installed Vulkan candidate started a usable hosted rendering/presentation path; hosted Vulkan requires VK_EXT_swapchain_maintenance1 with swapchainMaintenance1 enabled. See the preceding candidate errors."
            : _canvasRegistration is not null
                ? "No installed Vulkan candidate started a usable offscreen canvas rendering/presentation path; canvas rendering requires VK_EXT_swapchain_maintenance1 with swapchainMaintenance1 enabled. See the preceding candidate errors."
                : "No installed Vulkan candidate started a usable rendering/presentation path. See the preceding candidate errors.";
        throw new InvalidOperationException(failureMessage, lastError);
    }

    private void InitializeDevice(PhysicalDeviceProperties properties)
    {
        _presentFenceSupported = false;
        uint extensionCount = 0;
        Check(_vk.EnumerateDeviceExtensionProperties(_physicalDevice, (byte*)null, &extensionCount, null), "count device extensions");
        ExtensionProperties[] extensions = ReadEnumeration(extensionCount,
            (uint* actualCount, ExtensionProperties* values) =>
                _vk.EnumerateDeviceExtensionProperties(_physicalDevice, (byte*)null, actualCount, values),
            "enumerate device extensions");
        HashSet<string> available = ExtensionNames(extensions);
        if (!available.Contains(KhrSwapchain.ExtensionName))
            throw new InvalidOperationException("The device does not support VK_KHR_swapchain.");

        if (_propertiesApi is not null && (properties.ApiVersion >= Vk.Version12 || available.Contains("VK_KHR_driver_properties")))
        {
            var driver = new PhysicalDeviceDriverProperties { SType = StructureType.PhysicalDeviceDriverProperties };
            var query = new PhysicalDeviceProperties2 { SType = StructureType.PhysicalDeviceProperties2, PNext = &driver };
            _propertiesApi.GetPhysicalDeviceProperties2(_physicalDevice, &query);
            string? driverName = Marshal.PtrToStringUTF8((nint)driver.DriverName);
            string? driverInfo = Marshal.PtrToStringUTF8((nint)driver.DriverInfo);
            _deviceDescription += $"; driver {driverName} ({driverInfo})";
        }

        uint familyCount = 0;
        _vk.GetPhysicalDeviceQueueFamilyProperties(_physicalDevice, &familyCount, null);
        var families = new QueueFamilyProperties[familyCount];
        fixed (QueueFamilyProperties* data = families)
            _vk.GetPhysicalDeviceQueueFamilyProperties(_physicalDevice, &familyCount, data);
        familyCount = Math.Min(familyCount, (uint)families.Length);
        uint graphics = uint.MaxValue;
        uint presentation = uint.MaxValue;
        for (uint index = 0; index < familyCount; index++)
        {
            if (families[index].QueueCount == 0)
                continue;
            bool canDraw = (families[index].QueueFlags & QueueFlags.GraphicsBit) != 0;
            Check(_surfaceApi.GetPhysicalDeviceSurfaceSupport(_physicalDevice, index, _surface, out Bool32 canPresent),
                "query queue presentation support");
            if (canDraw && canPresent)
            {
                graphics = presentation = index;
                break;
            }
            if (canDraw && graphics == uint.MaxValue) graphics = index;
            if (canPresent && presentation == uint.MaxValue) presentation = index;
        }
        if (graphics == uint.MaxValue || presentation == uint.MaxValue)
            throw new InvalidOperationException("No graphics/presentation queue combination supports the native surface.");
        _graphicsFamily = graphics;
        _presentFamily = presentation;
        SurfaceFormatKHR[] surfaceFormats = ReadSurfaceFormats();
        _supportsTransparentFrameCorners = _roundedFrameRequested &&
            TrySelectTransparentSurfaceFormat(surfaceFormats, out _);
        CheckFifoSupport();

        var deviceExtensions = new List<string> { KhrSwapchain.ExtensionName };
        var maintenance = new PhysicalDeviceSwapchainMaintenance1FeaturesEXT
        {
            SType = StructureType.PhysicalDeviceSwapchainMaintenance1FeaturesExt
        };
        if (_surfaceMaintenanceAvailable && available.Contains("VK_EXT_swapchain_maintenance1"))
        {
            var features = new PhysicalDeviceFeatures2 { SType = StructureType.PhysicalDeviceFeatures2, PNext = &maintenance };
            _propertiesApi!.GetPhysicalDeviceFeatures2(_physicalDevice, &features);
            _presentFenceSupported = maintenance.SwapchainMaintenance1;
            if (_presentFenceSupported)
                deviceExtensions.Add("VK_EXT_swapchain_maintenance1");
        }
        if ((_hostedRegistration is not null || _canvasRegistration is not null) && !_presentFenceSupported)
            throw new HostedPresentationFenceUnavailableException(
                "Hosted Vulkan and offscreen canvas rendering require VK_EXT_swapchain_maintenance1 and the swapchainMaintenance1 device feature.");
        using var names = new Utf8Names(deviceExtensions);
        float priority = 1;
        DeviceQueueCreateInfo* queues = stackalloc DeviceQueueCreateInfo[2];
        queues[0] = new DeviceQueueCreateInfo
        {
            SType = StructureType.DeviceQueueCreateInfo,
            QueueFamilyIndex = graphics,
            QueueCount = 1,
            PQueuePriorities = &priority
        };
        queues[1] = queues[0];
        queues[1].QueueFamilyIndex = presentation;
        var create = new DeviceCreateInfo
        {
            SType = StructureType.DeviceCreateInfo,
            PNext = _presentFenceSupported ? &maintenance : null,
            QueueCreateInfoCount = graphics == presentation ? 1u : 2u,
            PQueueCreateInfos = queues,
            EnabledExtensionCount = (uint)names.Count,
            PpEnabledExtensionNames = names.Pointer
        };
        Check(_vk.CreateDevice(_physicalDevice, &create, null, out _device), "create logical device");
        if (!_vk.TryGetDeviceExtension(_instance, _device, out _swapchainApi))
            throw new InvalidOperationException("Vulkan KHR swapchain entry points could not be loaded.");
        _vk.GetDeviceQueue(_device, graphics, 0, out _graphicsQueue);
        _vk.GetDeviceQueue(_device, presentation, 0, out _presentQueue);
        var pool = new CommandPoolCreateInfo
        {
            SType = StructureType.CommandPoolCreateInfo,
            Flags = CommandPoolCreateFlags.ResetCommandBufferBit,
            QueueFamilyIndex = graphics
        };
        Check(_vk.CreateCommandPool(_device, &pool, null, out _commandPool), "create frame command pool");
        var commands = new CommandBufferAllocateInfo
        {
            SType = StructureType.CommandBufferAllocateInfo,
            CommandPool = _commandPool,
            Level = CommandBufferLevel.Primary,
            CommandBufferCount = 1
        };
        Check(_vk.AllocateCommandBuffers(_device, &commands, out _commandBuffer), "allocate frame command buffer");
        var fence = new FenceCreateInfo { SType = StructureType.FenceCreateInfo, Flags = FenceCreateFlags.SignaledBit };
        Check(_vk.CreateFence(_device, &fence, null, out _frameFence), "create frame fence");
        var semaphore = new SemaphoreCreateInfo { SType = StructureType.SemaphoreCreateInfo };
        Check(_vk.CreateSemaphore(_device, &semaphore, null, out _acquireSemaphore), "create image-acquire semaphore");
        _paintResources.InitializeDeviceResources(_physicalDevice, _device, properties.Limits.MaxImageDimension2D);
        if (_canvasRegistration is not null)
        {
            _paintResources.InitializeCanvasDescriptors();
            _canvasWorker = new VulkanCanvasWorker(_vk, _physicalDevice, _device, _graphicsQueue,
                _graphicsFamily, _canvasRegistration, SubmitCanvasCommands);
            _canvasWorker.Start();
        }
        Console.WriteLine($"Vulkan queues: graphics {graphics}, presentation {presentation}; "
            + (_presentFenceSupported ? "presentation fences enabled." : "presentation fences unavailable; conventional device-idle retirement has driver/WSI completion limitations."));
    }

    private static HashSet<string> ExtensionNames(ExtensionProperties[] properties)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (ExtensionProperties property in properties)
        {
            string? name = Marshal.PtrToStringUTF8((nint)property.ExtensionName);
            if (name is not null) names.Add(name);
        }
        return names;
    }

    private static string VersionText(uint version) => $"{version >> 22}.{(version >> 12) & 0x3FF}.{version & 0xFFF}";

    internal unsafe delegate Result Enumeration<T>(uint* count, T* values) where T : unmanaged;

    internal static T[] ReadEnumeration<T>(uint capacity, Enumeration<T> enumerate, string operation) where T : unmanaged
    {
        var values = new T[capacity];
        uint count = capacity;
        fixed (T* data = values)
            Check(enumerate(&count, data), operation);
        Array.Resize(ref values, (int)Math.Min(count, capacity));
        return values;
    }

    private sealed class HostedPresentationFenceUnavailableException(string message)
        : NotSupportedException(message) { }

    private sealed class Utf8Names : IDisposable
    {
        internal int Count { get; }
        internal byte** Pointer { get; }

        internal Utf8Names(IReadOnlyList<string> names)
        {
            Count = names.Count;
            byte** pointer = (byte**)Marshal.AllocHGlobal(Count * IntPtr.Size);
            int allocatedCount = 0;
            try
            {
                for (; allocatedCount < Count; allocatedCount++)
                    pointer[allocatedCount] = (byte*)Marshal.StringToCoTaskMemUTF8(names[allocatedCount]);
                Pointer = pointer;
            }
            catch
            {
                for (int index = 0; index < allocatedCount; index++)
                    Marshal.FreeCoTaskMem((nint)pointer[index]);
                Marshal.FreeHGlobal((nint)pointer);
                throw;
            }
        }

        public void Dispose()
        {
            for (int index = 0; index < Count; index++)
                Marshal.FreeCoTaskMem((nint)Pointer[index]);
            Marshal.FreeHGlobal((nint)Pointer);
        }
    }
}
