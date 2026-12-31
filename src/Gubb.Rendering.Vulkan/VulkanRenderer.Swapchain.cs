using System.Diagnostics;
using System.Linq;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using Semaphore = Silk.NET.Vulkan.Semaphore;

namespace Gubb.Rendering.Vulkan;

internal sealed unsafe partial class VulkanRenderer
{
    private SurfaceFormatKHR[] ReadSurfaceFormats()
    {
        uint count = 0;
        Check(_surfaceApi.GetPhysicalDeviceSurfaceFormats(_physicalDevice, _surface, &count, null), "count surface formats");
        if (count == 0)
            throw new InvalidOperationException("The native surface has no supported Vulkan formats.");
        var formats = new SurfaceFormatKHR[count];
        fixed (SurfaceFormatKHR* data = formats)
            Check(_surfaceApi.GetPhysicalDeviceSurfaceFormats(_physicalDevice, _surface, &count, data), "read surface formats");
        Array.Resize(ref formats, (int)Math.Min(count, (uint)formats.Length));
        if (formats.Length == 0)
            throw new InvalidOperationException("The native surface no longer exposes supported Vulkan formats.");
        return formats;
    }

    private bool TrySelectTransparentSurfaceFormat(SurfaceFormatKHR[] formats, out SurfaceFormatKHR selected)
    {
        Check(_surfaceApi.GetPhysicalDeviceSurfaceCapabilities(_physicalDevice, _surface, out SurfaceCapabilitiesKHR capabilities),
            "read transparent-corner surface capabilities");
        return TrySelectTransparentSurfaceFormat(formats, capabilities, out selected);
    }

    private bool TrySelectTransparentSurfaceFormat(SurfaceFormatKHR[] formats,
        SurfaceCapabilitiesKHR capabilities, out SurfaceFormatKHR selected)
    {
        selected = default;
        if (!_roundedFrameRequested ||
            (capabilities.SupportedCompositeAlpha & CompositeAlphaFlagsKHR.PreMultipliedBitKhr) == 0)
            return false;

        if (formats.Length == 1 && formats[0].Format == Format.Undefined)
        {
            selected = new SurfaceFormatKHR
            {
                Format = Format.B8G8R8A8Unorm,
                ColorSpace = formats[0].ColorSpace
            };
            return true;
        }

        Format[] preferred = [Format.B8G8R8A8Unorm, Format.R8G8B8A8Unorm];
        foreach (Format format in preferred)
        {
            foreach (SurfaceFormatKHR candidate in formats)
            {
                if (candidate.Format != format) continue;
                if (candidate.ColorSpace == ColorSpaceKHR.SpaceSrgbNonlinearKhr)
                {
                    selected = candidate;
                    return true;
                }
            }
        }

        foreach (Format format in preferred)
        {
            foreach (SurfaceFormatKHR candidate in formats)
            {
                if (candidate.Format != format) continue;
                selected = candidate;
                return true;
            }
        }

        return false;
    }

    private void CheckFifoSupport()
    {
        uint count = 0;
        Check(_surfaceApi.GetPhysicalDeviceSurfacePresentModes(_physicalDevice, _surface, &count, null), "count presentation modes");
        var modes = new PresentModeKHR[count];
        fixed (PresentModeKHR* data = modes)
            Check(_surfaceApi.GetPhysicalDeviceSurfacePresentModes(_physicalDevice, _surface, &count, data), "read presentation modes");
        Array.Resize(ref modes, (int)Math.Min(count, (uint)modes.Length));
        if (!modes.Contains(PresentModeKHR.FifoKhr))
            throw new InvalidOperationException("The native surface does not expose the required FIFO presentation mode.");
    }

    private bool CreateSwapchain(uint width, uint height, out long createElapsedTicks)
    {
        bool traceEnabled = VulkanSwapchainTraceSource.Log.IsEnabled();
        long createStart = traceEnabled ? Stopwatch.GetTimestamp() : 0;
        createElapsedTicks = 0;

        SurfaceFormatKHR format;
        CompositeAlphaFlagsKHR alpha;
        SwapchainKHR createdSwapchain;
        try
        {
            createdSwapchain = TryCreateSwapchainHandle(width, height, out format, out alpha);
        }
        finally
        {
            // Vulkan retires the old chain on native failure; preflight exits also discard it here.
            DestroySwapchainHandle();
        }

        if (createdSwapchain.Handle == 0)
            return false;

        _swapchain = createdSwapchain;
        KhrSwapchain swapchainApi = _swapchainApi!;
        uint count = 0;
        Check(swapchainApi.GetSwapchainImages(_device, _swapchain, &count, null), "count swapchain images");
        var images = new Image[count];
        fixed (Image* data = images)
            Check(swapchainApi.GetSwapchainImages(_device, _swapchain, &count, data), "get swapchain images");
        Array.Resize(ref images, (int)Math.Min(count, (uint)images.Length));
        if (images.Length == 0)
            throw new InvalidOperationException("The created Vulkan swapchain exposes no images.");

        _swapchainImages = images;
        count = (uint)images.Length;
        _views = new ImageView[count];
        _framebuffers = new Framebuffer[count];
        _presentSemaphores = new Semaphore[count];
        _presentFences = _presentFenceSupported ? new Fence[count] : [];

        EnsurePainter(format.Format);
        _colourFormat = format.Format;
        _colourSpace = format.ColorSpace;
        CreateHostedResources();

        for (int index = 0; index < images.Length; index++)
        {
            var view = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = images[index],
                ViewType = ImageViewType.Type2D,
                Format = format.Format,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };
            Result viewResult = _vk.CreateImageView(_device, &view, null, out ImageView createdView);
            _views[index] = CheckHandle(viewResult, createdView, "create swapchain image view");

            var framebuffer = new FramebufferCreateInfo
            {
                SType = StructureType.FramebufferCreateInfo,
                RenderPass = _renderPass,
                AttachmentCount = 1,
                PAttachments = &createdView,
                Width = _extent.Width,
                Height = _extent.Height,
                Layers = 1
            };
            Result framebufferResult = _vk.CreateFramebuffer(_device, &framebuffer, null, out Framebuffer createdFramebuffer);
            _framebuffers[index] = CheckHandle(framebufferResult, createdFramebuffer, "create framebuffer");

            var semaphore = new SemaphoreCreateInfo { SType = StructureType.SemaphoreCreateInfo };
            Result semaphoreResult = _vk.CreateSemaphore(_device, &semaphore, null, out Semaphore createdSemaphore);
            _presentSemaphores[index] = CheckHandle(semaphoreResult, createdSemaphore, "create per-image presentation semaphore");

            if (_presentFenceSupported)
            {
                var fence = new FenceCreateInfo { SType = StructureType.FenceCreateInfo };
                Result fenceResult = _vk.CreateFence(_device, &fence, null, out Fence createdFence);
                _presentFences[index] = CheckHandle(fenceResult, createdFence, "create per-image presentation fence");
            }
        }

        _framebufferGeneration++;
        Console.WriteLine($"Vulkan swapchain: requested {width}x{height}, actual {_extent.Width}x{_extent.Height}; "
            + $"format {format.Format}, colour space {format.ColorSpace}, FIFO, {count} images, composite alpha {alpha}.");
        if (traceEnabled)
            createElapsedTicks = Stopwatch.GetElapsedTime(createStart).Ticks;
        return true;
    }

    private SwapchainKHR TryCreateSwapchainHandle(uint width, uint height, out SurfaceFormatKHR format,
        out CompositeAlphaFlagsKHR alpha)
    {
        format = default;
        alpha = default;

        Check(_surfaceApi.GetPhysicalDeviceSurfaceCapabilities(_physicalDevice, _surface, out SurfaceCapabilitiesKHR capabilities),
            "read surface capabilities");
        _extent = capabilities.CurrentExtent.Width != uint.MaxValue
            ? capabilities.CurrentExtent
            : new Extent2D(Math.Clamp(width, capabilities.MinImageExtent.Width, capabilities.MaxImageExtent.Width),
                Math.Clamp(height, capabilities.MinImageExtent.Height, capabilities.MaxImageExtent.Height));
        if (_extent.Width == 0 || _extent.Height == 0)
            return default;
        if ((capabilities.SupportedUsageFlags & ImageUsageFlags.ColorAttachmentBit) == 0)
            throw new InvalidOperationException("The swapchain images cannot be used as colour attachments.");

        SurfaceFormatKHR[] formats = ReadSurfaceFormats();
        bool supportsTransparentFrameCorners = TrySelectTransparentSurfaceFormat(formats, capabilities, out format);
        if (!supportsTransparentFrameCorners)
        {
            format = formats[0];
            if (formats.Length == 1 && format.Format == Format.Undefined)
                format.Format = Format.B8G8R8A8Unorm;
            else
                foreach (SurfaceFormatKHR candidate in formats)
                    if (candidate.Format == Format.B8G8R8A8Unorm && candidate.ColorSpace == ColorSpaceKHR.SpaceSrgbNonlinearKhr)
                    {
                        format = candidate;
                        break;
                    }
        }

        uint imageCount = capabilities.MinImageCount + 1;
        if (capabilities.MaxImageCount > 0)
            imageCount = Math.Min(imageCount, capabilities.MaxImageCount);

        alpha = supportsTransparentFrameCorners
            ? CompositeAlphaFlagsKHR.PreMultipliedBitKhr
            : CompositeAlphaFlagsKHR.OpaqueBitKhr;
        if ((capabilities.SupportedCompositeAlpha & alpha) == 0)
        {
            uint supported = (uint)capabilities.SupportedCompositeAlpha;
            alpha = (CompositeAlphaFlagsKHR)(supported & (~supported + 1));
        }

        uint* families = stackalloc uint[2] { _graphicsFamily, _presentFamily };
        bool concurrent = _graphicsFamily != _presentFamily;
        bool supportsSurfaceReadback = (capabilities.SupportedUsageFlags & ImageUsageFlags.TransferSrcBit) != 0;
        ImageUsageFlags imageUsage = ImageUsageFlags.ColorAttachmentBit;
        if (supportsSurfaceReadback)
            imageUsage |= ImageUsageFlags.TransferSrcBit;

        var create = new SwapchainCreateInfoKHR
        {
            SType = StructureType.SwapchainCreateInfoKhr,
            Surface = _surface,
            OldSwapchain = _swapchain,
            MinImageCount = imageCount,
            ImageFormat = format.Format,
            ImageColorSpace = format.ColorSpace,
            ImageExtent = _extent,
            ImageArrayLayers = 1,
            ImageUsage = imageUsage,
            ImageSharingMode = concurrent ? SharingMode.Concurrent : SharingMode.Exclusive,
            QueueFamilyIndexCount = concurrent ? 2u : 0u,
            PQueueFamilyIndices = concurrent ? families : null,
            PreTransform = capabilities.CurrentTransform,
            CompositeAlpha = alpha,
            PresentMode = PresentModeKHR.FifoKhr,
            Clipped = true
        };

        Result result = _swapchainApi!.CreateSwapchain(_device, &create, null, out SwapchainKHR handle);
        SwapchainKHR createdSwapchain = CheckHandle(result, handle, "create swapchain");
        _supportsTransparentFrameCorners = supportsTransparentFrameCorners;
        _supportsSurfaceReadback = supportsSurfaceReadback;
        return createdSwapchain;
    }

    private void WaitForDeviceDuringRetirement()
    {
        // Draw has already waited for the submission and optional presentation fence.
        if (_presentFenceSupported)
            return;
        if (_hostedRegistration is not null || _canvasRegistration is not null)
        {
            _presentRetirementUnknown = _presentationPending;
            return;
        }
        // Core Vulkan has no presentation-completion fence. Its conventional idle-wait
        // retirement cannot promise a bounded driver call or formal WSI completion.
        Result result = _vk.DeviceWaitIdle(_device);
        if (result == Result.ErrorDeviceLost)
        {
            _deviceLost = true;
            _hostedReleaseReason = HostedVulkanReleaseReason.DeviceLost;
        }
        else if (result != Result.Success)
            _completionUnknown = true;
        Check(result, "wait for device during resource retirement");
    }

    private void DestroySwapchain()
    {
        ReleaseSwapchainResources(retirePainter: true);
        DestroySwapchainHandle();
    }

    private void ReleaseSwapchainResources(bool retirePainter = false)
    {
        if (_presentRetirementUnknown)
        {
            _retainParents = true;
            _retainedError = new InvalidOperationException("Hosted Vulkan presentation completion is not observable during swapchain replacement.");
            throw _retainedError;
        }
        // Callers have retired submitted use, or are doing diagnosed best-effort shutdown.
        // A failed recording is never submitted; later recordings begin with an explicit reset.
        Exception? hostedError = ReleaseHostedResources();
        if (hostedError is not null) throw hostedError;
        foreach (Framebuffer framebuffer in _framebuffers)
            if (framebuffer.Handle != 0) _vk.DestroyFramebuffer(_device, framebuffer, null);
        _framebuffers = [];
        if (retirePainter)
            RetirePainter();
        foreach (ImageView view in _views)
            if (view.Handle != 0) _vk.DestroyImageView(_device, view, null);
        _views = [];
        _swapchainImages = [];
        foreach (Semaphore semaphore in _presentSemaphores)
            if (semaphore.Handle != 0) _vk.DestroySemaphore(_device, semaphore, null);
        _presentSemaphores = [];
        foreach (Fence fence in _presentFences)
            if (fence.Handle != 0) _vk.DestroyFence(_device, fence, null);
        _presentFences = [];
        _pendingPresentFence = default;
    }

    private void DestroySwapchainHandle()
    {
        if (_swapchain.Handle != 0)
            _swapchainApi!.DestroySwapchain(_device, _swapchain, null);

        _swapchain = default;
    }

    internal static T CheckHandle<T>(Result result, T handle, string operation) where T : unmanaged
    {
        Check(result, operation);
        return handle;
    }

    private void EnsurePainter(Format format)
    {
        if (_renderPass.Handle != 0 && _drawPipelines is not null && _colourFormat == format)
            return;
        // Swapchain framebuffers have already been destroyed before a format change.
        RetirePainter();
        CreatePipeline(format);
        _painterGeneration++;
    }

    private void RetirePainter()
    {
        _drawPipelines?.Dispose();
        _drawPipelines = null;
        if (_renderPass.Handle != 0) _vk.DestroyRenderPass(_device, _renderPass, null);
        _renderPass = default;
    }

    private void CreateHostedResources()
    {
        if (_hostedRegistration is null) return;
        // Pair even a partial create with release. The application publishes its bundle transactionally.
        _hostedGeneration++;
        _hostedResourceContext = new HostedVulkanResources(_vk, _instance, _physicalDevice, _device, _renderPass,
            _hostedGeneration, _colourFormat, _colourSpace, SampleCountFlags.Count1Bit, 0, _extent);
        _hostedResourcesLive = true;
        try { _hostedRegistration.Create(_hostedResourceContext); }
        catch (Exception error)
        {
            _hostedCallbackFailed = true;
            _hostedReleaseReason = HostedVulkanReleaseReason.CreationFailed;
            Exception? releaseError = ReleaseHostedResources();
            if (releaseError is not null) throw new VulkanHostedCallbackException(new AggregateException(error, releaseError));
            throw new VulkanHostedCallbackException(error);
        }
    }

    private Exception? ReleaseHostedResources()
    {
        if (!_hostedResourcesLive) return null;
        _hostedResourcesLive = false;
        HostedVulkanResources resources = _hostedResourceContext!;
        _hostedResourceContext = null;
        try { _hostedRegistration!.Release(new HostedVulkanRelease(resources, _hostedReleaseReason)); return null; }
        catch (Exception error)
        {
            _hostedCallbackFailed = true;
            _retainParents = true;
            _retainedError = error;
            return new VulkanHostedCallbackException(error);
        }
    }
}
