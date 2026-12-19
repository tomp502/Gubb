using System.Runtime.InteropServices;
using Gubb.UiPilot.Protocol;
using Silk.NET.Vulkan;
using VulkanBuffer = Silk.NET.Vulkan.Buffer;

namespace Gubb.Rendering.Vulkan;

internal sealed unsafe partial class VulkanRenderer
{
    private CancellationTokenRegistration _surfaceCaptureCancellation;
    private SurfaceReadback? _surfaceReadbackPending;

    private sealed class SurfaceReadback(VulkanBuffer buffer, DeviceMemory memory, ulong byteLength)
    {
        internal VulkanBuffer Buffer { get; } = buffer;
        internal DeviceMemory Memory { get; } = memory;
        internal ulong ByteLength { get; } = byteLength;
    }

    private SurfaceReadback CreateSurfaceReadback()
    {
        ulong byteLength = checked((ulong)_extent.Width * _extent.Height * 4);
        if (byteLength > TestingProtocol.MaximumSurfaceScreenshotBytes)
            throw new InvalidOperationException("The Vulkan surface exceeds the 64 MiB screenshot limit.");

        var create = new BufferCreateInfo
        {
            SType = StructureType.BufferCreateInfo,
            Size = byteLength,
            Usage = BufferUsageFlags.TransferDstBit,
            SharingMode = SharingMode.Exclusive
        };
        Check(_vk.CreateBuffer(_device, &create, null, out VulkanBuffer buffer), "create surface screenshot buffer");
        DeviceMemory memory = default;
        try
        {
            _vk.GetBufferMemoryRequirements(_device, buffer, out MemoryRequirements requirements);
            memory = AllocateSurfaceReadbackMemory(requirements);
            Check(_vk.BindBufferMemory(_device, buffer, memory, 0), "bind surface screenshot memory");
            return new SurfaceReadback(buffer, memory, byteLength);
        }
        catch
        {
            if (memory.Handle != 0) _vk.FreeMemory(_device, memory, null);
            _vk.DestroyBuffer(_device, buffer, null);
            throw;
        }
    }

    private DeviceMemory AllocateSurfaceReadbackMemory(MemoryRequirements requirements)
    {
        _vk.GetPhysicalDeviceMemoryProperties(_physicalDevice, out PhysicalDeviceMemoryProperties properties);
        MemoryPropertyFlags required = MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit;
        for (uint index = 0; index < properties.MemoryTypeCount; index++)
        {
            if ((requirements.MemoryTypeBits & (1u << (int)index)) == 0 ||
                (properties.MemoryTypes[(int)index].PropertyFlags & required) != required)
                continue;

            var allocation = new MemoryAllocateInfo
            {
                SType = StructureType.MemoryAllocateInfo,
                AllocationSize = requirements.Size,
                MemoryTypeIndex = index
            };
            Check(_vk.AllocateMemory(_device, &allocation, null, out DeviceMemory memory),
                "allocate surface screenshot memory");
            return memory;
        }

        throw new NotSupportedException("No Vulkan memory type provides host-visible coherent surface screenshot memory.");
    }

    private TestingSurfacePixels ReadSurfacePixels(SurfaceReadback readback, bool roundedFrameCorners)
    {
        bool bgra = _colourFormat is Format.B8G8R8A8Unorm or Format.B8G8R8A8Srgb;
        bool rgba = _colourFormat is Format.R8G8B8A8Unorm or Format.R8G8B8A8Srgb;
        if (!bgra && !rgba)
            throw new NotSupportedException($"The Vulkan surface format {_colourFormat} cannot be returned as 8-bit RGBA pixels.");

        void* mapped;
        Check(_vk.MapMemory(_device, readback.Memory, 0, readback.ByteLength, 0, &mapped),
            "map surface screenshot memory");
        try
        {
            int byteLength = checked((int)readback.ByteLength);
            var bytes = new byte[byteLength];
            Marshal.Copy((nint)mapped, bytes, 0, byteLength);
            if (rgba)
            {
                for (int index = 0; index < bytes.Length; index += 4)
                    (bytes[index], bytes[index + 2]) = (bytes[index + 2], bytes[index]);
            }

            return new TestingSurfacePixels(checked((int)_extent.Width), checked((int)_extent.Height),
                "bgra8-premultiplied", bytes, roundedFrameCorners);
        }
        finally
        {
            _vk.UnmapMemory(_device, readback.Memory);
        }
    }

    private void DestroySurfaceReadback(SurfaceReadback readback)
    {
        _vk.DestroyBuffer(_device, readback.Buffer, null);
        _vk.FreeMemory(_device, readback.Memory, null);
    }

    private void CompleteSurfaceCapture(TaskCompletionSource<TestingSurfacePixels> completion,
        TestingSurfacePixels? pixels, Exception? error = null)
    {
        if (ReferenceEquals(_surfaceCapture, completion)) _surfaceCapture = null;
        _surfaceCaptureCancellation.Dispose();
        if (error is not null) completion.TrySetException(error);
        else completion.TrySetResult(pixels!);
    }
}
