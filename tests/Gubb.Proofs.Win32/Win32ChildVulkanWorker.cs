using Gubb.Proofs.Shared;
using Gubb.Hosting.Vulkan;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;

namespace Gubb.Proofs.Win32;

internal sealed class Win32ChildVulkanWorker
{
    private readonly ChildVulkanWorker _worker;

    /// <summary>Starts the shared child presenter for the borrowed Win32 instance and child window.</summary>
    internal Win32ChildVulkanWorker(nint instance, nint hwnd)
    {
        if (instance == 0) throw new ArgumentOutOfRangeException(nameof(instance));
        if (hwnd == 0) throw new ArgumentOutOfRangeException(nameof(hwnd));
        _worker = new ChildVulkanWorker(KhrWin32Surface.ExtensionName,
            (vk, vulkanInstance) => CreateSurface(vk, vulkanInstance, instance, hwnd),
            "Gubb child Vulkan presenter");
    }

    /// <summary>Completes once with the terminal result; an unknown result requires retaining and pumping native owners.</summary>
    internal Task<ChildVulkanStopResult> Completion => _worker.Completion;

    internal void Update(uint pixelWidth, uint pixelHeight, bool drawable, bool paused = false) =>
        _worker.Update(pixelWidth, pixelHeight, drawable, paused);

    internal Task<ChildVulkanStopResult> StopAsync() => _worker.StopAsync();

    private static unsafe SurfaceKHR CreateSurface(Vk vk, Instance instance, nint windowInstance, nint hwnd)
    {
        if (!vk.TryGetInstanceExtension(instance, out KhrWin32Surface extension))
            throw new InvalidOperationException("VK_KHR_win32_surface was not loaded.");
        using (extension)
        {
            var info = new Win32SurfaceCreateInfoKHR
            {
                SType = StructureType.Win32SurfaceCreateInfoKhr,
                Hinstance = windowInstance,
                Hwnd = hwnd
            };
            Result result = extension.CreateWin32Surface(instance, in info, null, out SurfaceKHR surface);
            if (result != Result.Success)
                throw new InvalidOperationException($"vkCreateWin32SurfaceKHR failed: {result}.");
            return surface;
        }
    }
}
