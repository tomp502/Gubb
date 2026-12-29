using System.Numerics;
using Gubb.Drawing;
using Silk.NET.Vulkan;

namespace Gubb.Rendering.Vulkan;

internal sealed unsafe partial class VulkanPaintResources
{
    private readonly List<VulkanOpacityTarget> _opacityTargets = [];
    private RenderPass _opacityRenderPass;
    private Format _opacityFormat;
    private DeviceMemory _opacityMemory;
    private Pipeline _recordingPremultipliedRectanglePipeline;
    private Pipeline _recordingBlurPipeline;
    private Pipeline _recordingBackdropGroupPipeline;
    private Pipeline _recordingShapeClipPipeline;
    private PipelineLayout _recordingShapeClipPipelineLayout;

    internal sealed class VulkanOpacityTarget
    {
        internal required PixelBounds Bounds { get; init; }
        internal required float Opacity { get; set; }
        internal required Extent2D Extent { get; init; }
        internal MemoryRequirements MemoryRequirements;
        internal Image Image;
        internal ImageView View;
        internal Framebuffer Framebuffer;
        internal DescriptorPool DescriptorPool;
        internal DescriptorSet DescriptorSet;
        internal DescriptorPool BackdropDescriptorPool;
        internal DescriptorSet BackdropDescriptorSet;
        internal bool IsShapeMask;
        internal Silk.NET.Vulkan.Buffer MaskStaging;
        internal DeviceMemory MaskStagingMemory;
    }

    internal void PrepareOpacityTargets(IReadOnlyList<VulkanOpacityGroupPlan.Group> groups, Format format)
    {
        if (groups.Count == 0) return;
        if (_opacityTargets.Count != 0 || _opacityMemory.Handle != 0)
            throw new InvalidOperationException("Previous opacity targets have not retired.");

        Extent2D maximumExtent = ValidateOpacityFormat(format);
        if (_opacityRenderPass.Handle == 0 || _opacityFormat != format)
            CreateOpacityRenderPass(format);

        try
        {
            for (int index = 0; index < groups.Count; index++)
            {
                VulkanOpacityGroupPlan.Group group = groups[index];
                if (group.VisibleBounds.IsEmpty || !TryCreateOffscreenRect(group.SourceBounds, out Rect2D rectangle))
                    throw new InvalidOperationException("An opacity target plan must contain visible pixels.");
                if (rectangle.Extent.Width > maximumExtent.Width || rectangle.Extent.Height > maximumExtent.Height)
                    throw new NotSupportedException($"The device cannot create an opacity group image at {rectangle.Extent.Width}x{rectangle.Extent.Height}.");
                var target = new VulkanOpacityTarget
                {
                    Bounds = new PixelBounds(rectangle.Offset.X, rectangle.Offset.Y, rectangle.Extent.Width, rectangle.Extent.Height),
                    Opacity = group.Opacity,
                    Extent = rectangle.Extent
                };
                _opacityTargets.Add(target);
                CreateOpacityImage(target, format);
                group.Target = target;

                if (group.ShapeClip is { } shape)
                {
                    var maskTarget = new VulkanOpacityTarget
                    {
                        Bounds = target.Bounds,
                        Opacity = 1,
                        Extent = target.Extent,
                        IsShapeMask = true
                    };
                    _opacityTargets.Add(maskTarget);
                    CreateShapeMask(maskTarget, shape);
                    group.ShapeMaskTarget = maskTarget;
                }

                VulkanBlurGroupBegin? blur = group.Blur;
                if (blur is not null && blur.FilterX > 0)
                    group.FilterXTarget = CreateBlurTarget(target.Bounds, target.Extent, format);
                if (blur is not null && blur.FilterY > 0)
                    group.FilterYTarget = CreateBlurTarget(target.Bounds, target.Extent, format);
                if (group.Blur is not null)
                    group.CompositeTarget.Opacity = group.Opacity;
                if (blur is not null && (blur.BackdropX > 0 || blur.BackdropY > 0) &&
                    !group.BackdropSampleBounds.IsEmpty)
                {
                    group.BackdropTarget = CreateBlurTarget(target.Bounds, target.Extent, format);
                    if (blur.BackdropX > 0)
                        group.BackdropXTarget = CreateBlurTarget(target.Bounds, target.Extent, format);
                    if (blur.BackdropY > 0)
                        group.BackdropYTarget = CreateBlurTarget(target.Bounds, target.Extent, format);
                    group.BackdropPanel = blur.Panel.Map(blur.DisplayTransform);
                }
            }

            MemoryRequirements[] usedRequirements = _opacityTargets.Select(target => target.MemoryRequirements).ToArray();
            VulkanOpacityGroupPlan.MemoryLayout layout = VulkanOpacityGroupPlan.CreateMemoryLayout(usedRequirements);
            MemoryRequirements allocationRequirements = new()
            {
                Size = layout.Size,
                Alignment = 1,
                MemoryTypeBits = layout.MemoryTypeBits
            };
            _opacityMemory = AllocateMemory(allocationRequirements, MemoryPropertyFlags.DeviceLocalBit);

            for (int index = 0; index < _opacityTargets.Count; index++)
            {
                VulkanOpacityTarget target = _opacityTargets[index];
                VulkanRenderer.Check(_vk.BindImageMemory(_device, target.Image, _opacityMemory, layout.Offsets[index]),
                    "bind opacity group image memory");
                CreateOpacityView(target, target.IsShapeMask ? Format.R8Unorm : format);
                if (!target.IsShapeMask) CreateOpacityFramebuffer(target);
                CreateOpacityDescriptor(target);
            }
            foreach (VulkanOpacityGroupPlan.Group group in groups)
            {
                if (group.BackdropTarget is { } backdropTarget)
                    CreateBackdropCompositeDescriptor(group, backdropTarget);
            }
        }
        catch
        {
            DestroyOpacityTargets();
            throw;
        }
    }

    private VulkanOpacityTarget CreateBlurTarget(PixelBounds bounds, Extent2D extent, Format format)
    {
        var target = new VulkanOpacityTarget { Bounds = bounds, Opacity = 1, Extent = extent };
        _opacityTargets.Add(target);
        CreateOpacityImage(target, format);
        return target;
    }

    private static bool TryCreateOffscreenRect(PixelBounds bounds, out Rect2D rectangle)
    {
        int left = checked((int)Math.Floor(bounds.X));
        int top = checked((int)Math.Floor(bounds.Y));
        int right = checked((int)Math.Ceiling(bounds.X + bounds.Width));
        int bottom = checked((int)Math.Ceiling(bounds.Y + bounds.Height));
        if (right <= left || bottom <= top)
        {
            rectangle = default;
            return false;
        }

        rectangle = new Rect2D(new Offset2D(left, top),
            new Extent2D((uint)(right - left), (uint)(bottom - top)));
        return true;
    }

    internal void BeginOpacityTarget(VulkanOpacityTarget target)
        => BeginTarget(target, new ClearColorValue(0, 0, 0, 0));

    internal void BeginBackdropTarget(VulkanOpacityTarget target, bool opaqueRoot, PixelBounds sampleBounds)
        => BeginTarget(target, opaqueRoot
            ? new ClearColorValue(0, 0, 0, 1)
            : new ClearColorValue(0, 0, 0, 0), sampleBounds);

    private void BeginTarget(VulkanOpacityTarget target, ClearColorValue clearColour, PixelBounds? recordingClip = null)
    {
        var clear = new ClearValue { Color = clearColour };
        var pass = new RenderPassBeginInfo
        {
            SType = StructureType.RenderPassBeginInfo,
            RenderPass = _opacityRenderPass,
            Framebuffer = target.Framebuffer,
            RenderArea = new Rect2D(default, target.Extent),
            ClearValueCount = 1,
            PClearValues = &clear
        };
        _vk.CmdBeginRenderPass(_recordingCommandBuffer, &pass, SubpassContents.Inline);
        _recordingTargetExtent = target.Extent;
        _recordingOriginX = target.Bounds.X;
        _recordingOriginY = target.Bounds.Y;
        _recordingClipBounds = recordingClip;
        BindDrawState();
    }

    internal void EndOpacityTarget(VulkanOpacityTarget target)
    {
        _vk.CmdEndRenderPass(_recordingCommandBuffer);
        ImageMemoryBarrier barrier = new()
        {
            SType = StructureType.ImageMemoryBarrier,
            SrcAccessMask = AccessFlags.ColorAttachmentWriteBit,
            DstAccessMask = AccessFlags.ShaderReadBit,
            OldLayout = ImageLayout.ShaderReadOnlyOptimal,
            NewLayout = ImageLayout.ShaderReadOnlyOptimal,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = target.Image,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
        };
        _vk.CmdPipelineBarrier(_recordingCommandBuffer, PipelineStageFlags.ColorAttachmentOutputBit,
            PipelineStageFlags.FragmentShaderBit, 0, 0, null, 0, null, 1, &barrier);
        _recordingClipBounds = null;
        SetRootDrawingExtent();
    }

    private void SetRootDrawingExtent()
    {
        _recordingTargetExtent = _recordingExtent;
        _recordingOriginX = 0;
        _recordingOriginY = 0;
    }

    internal void RecordOpacityComposite(VulkanOpacityGroupPlan.Group group)
    {
        VulkanOpacityTarget target = group.CompositeTarget;
        PixelBounds visible = group.VisibleBounds;
        if (!SetClip(visible, out _)) return;
        RoundedBoxContour? previousRoundedClip = _activeRoundedClip;
        _activeRoundedClip = null;
        try
        {
            VulkanOpacityTarget? mask = group.ShapeMaskTarget;
            Pipeline pipeline = mask is null ? _recordingPremultipliedRectanglePipeline : _recordingShapeClipPipeline;
            PipelineLayout layout = mask is null ? _recordingPipelineLayout : _recordingShapeClipPipelineLayout;
            DescriptorSet* sets = stackalloc DescriptorSet[2] { target.DescriptorSet, mask?.DescriptorSet ?? default };

            _vk.CmdBindPipeline(_recordingCommandBuffer, PipelineBindPoint.Graphics, pipeline);
            _vk.CmdBindDescriptorSets(_recordingCommandBuffer, PipelineBindPoint.Graphics,
                layout, 0, mask is null ? 1u : 2u, sets, 0, null);
            DrawQuad(target.Bounds, new Vector4(1, 1, 1, target.Opacity),
                new Vector4(0, 0, 1, 1), true, modeOverride: 3, pipelineLayout: layout);
        }
        finally
        {
            _activeRoundedClip = previousRoundedClip;
            BindDrawState();
        }
    }

    internal void RecordBlurPass(VulkanOpacityTarget source, VulkanOpacityTarget target, float sigma,
        bool horizontal, bool mirrorEdges = false, PixelBounds? mirrorBounds = null)
    {
        if (!SetClip(target.Bounds, out _)) return;
        _vk.CmdBindPipeline(_recordingCommandBuffer, PipelineBindPoint.Graphics, _recordingBlurPipeline);
        DescriptorSet set = source.DescriptorSet;
        _vk.CmdBindDescriptorSets(_recordingCommandBuffer, PipelineBindPoint.Graphics,
            _recordingPipelineLayout, 0, 1, &set, 0, null);
        Vector4 samplingBounds = mirrorBounds is { } bounds
            ? new Vector4(bounds.X - source.Bounds.X, bounds.Y - source.Bounds.Y, bounds.Width, bounds.Height)
            : default;
        DrawQuad(target.Bounds, new Vector4(sigma, horizontal ? 1 : 0, mirrorEdges ? 1 : 0, 0),
            new Vector4(0, 0, 1, 1), true, bottomBorder: samplingBounds, modeOverride: 4);
        BindDrawState();
    }

    internal void RecordBackdropComposite(VulkanOpacityGroupPlan.Group group)
    {
        if (group.BackdropPanel is not { } panel || group.BackdropTarget is not { } target) return;
        if (!SetClip(group.BackdropSampleBounds, out _)) return;
        RoundedBoxContour? previousRoundedClip = _activeRoundedClip;
        _activeRoundedClip = panel;
        try
        {
            _vk.CmdBindPipeline(_recordingCommandBuffer, PipelineBindPoint.Graphics, _recordingBackdropGroupPipeline);
            DescriptorSet set = target.BackdropDescriptorSet;
            _vk.CmdBindDescriptorSets(_recordingCommandBuffer, PipelineBindPoint.Graphics,
                _recordingBackdropPipelineLayout, 0, 1, &set, 0, null);
            DrawQuad(group.CompositeTarget.Bounds, new Vector4(group.Opacity, 0, 0, 0),
                new Vector4(0, 0, 1, 1), true, modeOverride: 4,
                pipelineLayout: _recordingBackdropPipelineLayout);
        }
        finally
        {
            _activeRoundedClip = previousRoundedClip;
            BindDrawState();
        }
    }

    internal void DiscardOpacityTargets() => DestroyOpacityTargets();

    private void CreateOpacityRenderPass(Format format)
    {
        if (_opacityRenderPass.Handle != 0)
        {
            DestroyOpacityTargets();
            _vk.DestroyRenderPass(_device, _opacityRenderPass, null);
            _opacityRenderPass = default;
        }
        var attachment = new AttachmentDescription
        {
            Format = format,
            Samples = SampleCountFlags.Count1Bit,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            StencilLoadOp = AttachmentLoadOp.DontCare,
            StencilStoreOp = AttachmentStoreOp.DontCare,
            InitialLayout = ImageLayout.Undefined,
            FinalLayout = ImageLayout.ShaderReadOnlyOptimal
        };
        var colour = new AttachmentReference(0, ImageLayout.ColorAttachmentOptimal);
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
        Result result = _vk.CreateRenderPass(_device, &create, null, out RenderPass renderPass);
        VulkanRenderer.Check(result, "create opacity group render pass");
        _opacityRenderPass = renderPass;
        _opacityFormat = format;
    }

    private Extent2D ValidateOpacityFormat(Format format)
    {
        if (format is not (Format.B8G8R8A8Unorm or Format.B8G8R8A8Srgb or Format.R8G8B8A8Unorm or Format.R8G8B8A8Srgb))
            throw new NotSupportedException($"The Vulkan surface format {format} does not provide the 8-bit alpha channel needed for opacity groups.");
        _vk.GetPhysicalDeviceProperties(_physicalDevice, out PhysicalDeviceProperties properties);
        _vk.GetPhysicalDeviceFormatProperties(_physicalDevice, format, out FormatProperties formatProperties);
        const FormatFeatureFlags requiredFeatures = FormatFeatureFlags.ColorAttachmentBit |
            FormatFeatureFlags.ColorAttachmentBlendBit | FormatFeatureFlags.SampledImageBit;
        if ((formatProperties.OptimalTilingFeatures & requiredFeatures) != requiredFeatures)
            throw new NotSupportedException($"The Vulkan surface format {format} cannot blend and sample an opacity group.");

        ImageUsageFlags usage = ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.SampledBit;
        Result result = _vk.GetPhysicalDeviceImageFormatProperties(_physicalDevice, format, ImageType.Type2D,
            ImageTiling.Optimal, usage, 0, out ImageFormatProperties supported);
        VulkanRenderer.Check(result, "query opacity group image usage support");
        if ((supported.SampleCounts & SampleCountFlags.Count1Bit) == 0)
            throw new NotSupportedException("The device cannot create single-sample opacity group images.");
        return new Extent2D(Math.Min(supported.MaxExtent.Width,
                Math.Min(properties.Limits.MaxFramebufferWidth, properties.Limits.MaxImageDimension2D)),
            Math.Min(supported.MaxExtent.Height,
                Math.Min(properties.Limits.MaxFramebufferHeight, properties.Limits.MaxImageDimension2D)));
    }

    private void CreateOpacityImage(VulkanOpacityTarget target, Format format)
    {
        var create = new ImageCreateInfo
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Format = format,
            Extent = new Extent3D(target.Extent.Width, target.Extent.Height, 1),
            MipLevels = 1,
            ArrayLayers = 1,
            Samples = SampleCountFlags.Count1Bit,
            Tiling = ImageTiling.Optimal,
            Usage = ImageUsageFlags.SampledBit | (target.IsShapeMask
                ? ImageUsageFlags.TransferDstBit : ImageUsageFlags.ColorAttachmentBit),
            SharingMode = SharingMode.Exclusive,
            InitialLayout = ImageLayout.Undefined
        };
        Result result = _vk.CreateImage(_device, &create, null, out Image image);
        VulkanRenderer.Check(result, "create opacity group image");
        target.Image = image;
        _vk.GetImageMemoryRequirements(_device, image, out MemoryRequirements requirements);
        target.MemoryRequirements = requirements;
    }

    private void CreateShapeMask(VulkanOpacityTarget target, ShapeContour shape)
    {
        int width = checked((int)target.Extent.Width);
        int height = checked((int)target.Extent.Height);
        ReadOnlyMemory<byte> coverage = shape.GetCoverageMask(checked((int)target.Bounds.X),
            checked((int)target.Bounds.Y), width, height);

        CreateOpacityImage(target, Format.R8Unorm);
        var staging = new BufferCreateInfo
        {
            SType = StructureType.BufferCreateInfo,
            Size = (ulong)coverage.Length,
            Usage = BufferUsageFlags.TransferSrcBit,
            SharingMode = SharingMode.Exclusive
        };
        VulkanRenderer.Check(_vk.CreateBuffer(_device, &staging, null, out Silk.NET.Vulkan.Buffer buffer),
            "create shape coverage staging buffer");
        target.MaskStaging = buffer;
        _vk.GetBufferMemoryRequirements(_device, target.MaskStaging, out MemoryRequirements stagingMemory);
        target.MaskStagingMemory = AllocateMemory(stagingMemory,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        VulkanRenderer.Check(_vk.BindBufferMemory(_device, target.MaskStaging, target.MaskStagingMemory, 0),
            "bind shape coverage staging memory");
        void* mapped;
        VulkanRenderer.Check(_vk.MapMemory(_device, target.MaskStagingMemory, 0, (ulong)coverage.Length, 0, &mapped),
            "map shape coverage staging memory");
        try { coverage.Span.CopyTo(new Span<byte>(mapped, coverage.Length)); }
        finally { _vk.UnmapMemory(_device, target.MaskStagingMemory); }
    }

    private void CreateOpacityView(VulkanOpacityTarget target, Format format)
    {
        var create = new ImageViewCreateInfo
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = target.Image,
            ViewType = ImageViewType.Type2D,
            Format = format,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
        };
        Result result = _vk.CreateImageView(_device, &create, null, out ImageView view);
        VulkanRenderer.Check(result, "create opacity group image view");
        target.View = view;
    }

    private void CreateOpacityFramebuffer(VulkanOpacityTarget target)
    {
        ImageView view = target.View;
        var create = new FramebufferCreateInfo
        {
            SType = StructureType.FramebufferCreateInfo,
            RenderPass = _opacityRenderPass,
            AttachmentCount = 1,
            PAttachments = &view,
            Width = target.Extent.Width,
            Height = target.Extent.Height,
            Layers = 1
        };
        Result result = _vk.CreateFramebuffer(_device, &create, null, out Framebuffer framebuffer);
        VulkanRenderer.Check(result, "create opacity group framebuffer");
        target.Framebuffer = framebuffer;
    }

    private void CreateOpacityDescriptor(VulkanOpacityTarget target)
    {
        var size = new DescriptorPoolSize(DescriptorType.CombinedImageSampler, 1);
        var pool = new DescriptorPoolCreateInfo
        {
            SType = StructureType.DescriptorPoolCreateInfo,
            MaxSets = 1,
            PoolSizeCount = 1,
            PPoolSizes = &size
        };
        Result result = _vk.CreateDescriptorPool(_device, &pool, null, out DescriptorPool descriptorPool);
        VulkanRenderer.Check(result, "create opacity group descriptor pool");
        target.DescriptorPool = descriptorPool;
        DescriptorSetLayout layout = _atlasSetLayout;
        var allocate = new DescriptorSetAllocateInfo
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = target.DescriptorPool,
            DescriptorSetCount = 1,
            PSetLayouts = &layout
        };
        VulkanRenderer.Check(_vk.AllocateDescriptorSets(_device, &allocate, out DescriptorSet descriptorSet),
            "allocate opacity group descriptor set");
        target.DescriptorSet = descriptorSet;
        var imageInfo = new DescriptorImageInfo(_atlasSampler, target.View, ImageLayout.ShaderReadOnlyOptimal);
        var write = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = target.DescriptorSet,
            DstBinding = 0,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.CombinedImageSampler,
            PImageInfo = &imageInfo
        };
        _vk.UpdateDescriptorSets(_device, 1, &write, 0, null);
    }

    private void CreateBackdropCompositeDescriptor(VulkanOpacityGroupPlan.Group group, VulkanOpacityTarget target)
    {
        var size = new DescriptorPoolSize(DescriptorType.CombinedImageSampler, 3);
        var pool = new DescriptorPoolCreateInfo
        {
            SType = StructureType.DescriptorPoolCreateInfo,
            MaxSets = 1,
            PoolSizeCount = 1,
            PPoolSizes = &size
        };
        VulkanRenderer.Check(_vk.CreateDescriptorPool(_device, &pool, null, out target.BackdropDescriptorPool),
            "create backdrop composite descriptor pool");
        DescriptorSetLayout layout = _backdropSetLayout;
        var allocate = new DescriptorSetAllocateInfo
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = target.BackdropDescriptorPool,
            DescriptorSetCount = 1,
            PSetLayouts = &layout
        };
        VulkanRenderer.Check(_vk.AllocateDescriptorSets(_device, &allocate, out target.BackdropDescriptorSet),
            "allocate backdrop composite descriptor set");
        DescriptorImageInfo* imageInfos = stackalloc DescriptorImageInfo[3]
        {
            new(_atlasSampler, target.View, ImageLayout.ShaderReadOnlyOptimal),
            new(_atlasSampler, group.BackdropCompositeTarget.View, ImageLayout.ShaderReadOnlyOptimal),
            new(_atlasSampler, group.CompositeTarget.View, ImageLayout.ShaderReadOnlyOptimal)
        };
        WriteDescriptorSet* writes = stackalloc WriteDescriptorSet[3];
        for (uint index = 0; index < 3; index++)
        {
            writes[index] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = target.BackdropDescriptorSet,
                DstBinding = index,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = imageInfos + index
            };
        }
        _vk.UpdateDescriptorSets(_device, 3, writes, 0, null);
    }

    private void DestroyOpacityTargets()
    {
        foreach (VulkanOpacityTarget target in _opacityTargets)
        {
            if (target.BackdropDescriptorPool.Handle != 0)
                _vk.DestroyDescriptorPool(_device, target.BackdropDescriptorPool, null);
            target.BackdropDescriptorPool = default;
            target.BackdropDescriptorSet = default;
        }
        foreach (VulkanOpacityTarget target in _opacityTargets)
            DestroyOpacityTarget(target);
        _opacityTargets.Clear();
        if (_opacityMemory.Handle != 0) _vk.FreeMemory(_device, _opacityMemory, null);
        _opacityMemory = default;
    }

    private void DestroyOpacityTarget(VulkanOpacityTarget target)
    {
        if (target.MaskStaging.Handle != 0) _vk.DestroyBuffer(_device, target.MaskStaging, null);
        if (target.MaskStagingMemory.Handle != 0) _vk.FreeMemory(_device, target.MaskStagingMemory, null);
        if (target.DescriptorPool.Handle != 0) _vk.DestroyDescriptorPool(_device, target.DescriptorPool, null);
        if (target.Framebuffer.Handle != 0) _vk.DestroyFramebuffer(_device, target.Framebuffer, null);
        if (target.View.Handle != 0) _vk.DestroyImageView(_device, target.View, null);
        if (target.Image.Handle != 0) _vk.DestroyImage(_device, target.Image, null);
        target.DescriptorPool = default;
        target.Framebuffer = default;
        target.View = default;
        target.Image = default;
    }
}
