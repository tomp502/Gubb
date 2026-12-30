using Gubb.Drawing;
using Silk.NET.Vulkan;
using VulkanBuffer = Silk.NET.Vulkan.Buffer;

namespace Gubb.Rendering.Vulkan;

internal sealed unsafe partial class VulkanRenderer
{
    private void RecordFrame(uint imageIndex, IReadOnlyList<VulkanDrawOperation> operations,
        List<VulkanOpacityGroupPlan.Item>? opacityGroups, RoundedBoxContour? frameCornerContour, double scale,
        VulkanBuffer surfaceReadback = default)
    {
        Check(_vk.ResetCommandBuffer(_commandBuffer, 0), "reset frame command buffer");
        var begin = new CommandBufferBeginInfo
        {
            SType = StructureType.CommandBufferBeginInfo,
            Flags = CommandBufferUsageFlags.OneTimeSubmitBit
        };
        Check(_vk.BeginCommandBuffer(_commandBuffer, &begin), "begin frame commands");
        _paintResources.RecordUploads();
        if (opacityGroups is not null) RecordOpacityGroups(operations, opacityGroups);
        var clear = new ClearValue { Color = new ClearColorValue(0f, 0f, 0f, 1f) };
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
        _paintResources.BindDrawState();
        if (opacityGroups is null) RecordDrawingOperations(operations);
        else RecordDrawingItems(operations, opacityGroups);
        if (_supportsTransparentFrameCorners && frameCornerContour is { IsRounded: true } contour)
            ClearFrameCornerSpans(contour, scale);
        _vk.CmdEndRenderPass(_commandBuffer);
        if (surfaceReadback.Handle != 0)
            RecordSurfaceReadback(_swapchainImages[imageIndex], surfaceReadback);
        Check(_vk.EndCommandBuffer(_commandBuffer), "end frame commands");
    }

    private void RecordSurfaceReadback(Image image, VulkanBuffer destination)
    {
        var toTransfer = new ImageMemoryBarrier
        {
            SType = StructureType.ImageMemoryBarrier,
            SrcAccessMask = AccessFlags.ColorAttachmentWriteBit,
            DstAccessMask = AccessFlags.TransferReadBit,
            OldLayout = ImageLayout.PresentSrcKhr,
            NewLayout = ImageLayout.TransferSrcOptimal,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = image,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
        };
        _vk.CmdPipelineBarrier(_commandBuffer, PipelineStageFlags.ColorAttachmentOutputBit,
            PipelineStageFlags.TransferBit, 0, 0, null, 0, null, 1, &toTransfer);

        var copy = new BufferImageCopy
        {
            ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
            ImageExtent = new Extent3D(_extent.Width, _extent.Height, 1)
        };
        _vk.CmdCopyImageToBuffer(_commandBuffer, image, ImageLayout.TransferSrcOptimal, destination, 1, &copy);

        var toHost = new BufferMemoryBarrier
        {
            SType = StructureType.BufferMemoryBarrier,
            SrcAccessMask = AccessFlags.TransferWriteBit,
            DstAccessMask = AccessFlags.HostReadBit,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Buffer = destination,
            Offset = 0,
            Size = Vk.WholeSize
        };
        _vk.CmdPipelineBarrier(_commandBuffer, PipelineStageFlags.TransferBit, PipelineStageFlags.HostBit,
            0, 0, null, 1, &toHost, 0, null);

        var toPresent = new ImageMemoryBarrier
        {
            SType = StructureType.ImageMemoryBarrier,
            SrcAccessMask = AccessFlags.TransferReadBit,
            OldLayout = ImageLayout.TransferSrcOptimal,
            NewLayout = ImageLayout.PresentSrcKhr,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = image,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
        };
        _vk.CmdPipelineBarrier(_commandBuffer, PipelineStageFlags.TransferBit, PipelineStageFlags.BottomOfPipeBit,
            0, 0, null, 0, null, 1, &toPresent);
    }

    private void ClearFrameCornerSpans(RoundedBoxContour contour, double scale)
    {
        int pixelWidth = checked((int)_extent.Width);
        int pixelHeight = checked((int)_extent.Height);
        var completed = new List<ClearRect>();
        double topRadius = Math.Max(contour.TopLeft.Vertical, contour.TopRight.Vertical);
        double bottomRadius = Math.Max(contour.BottomLeft.Vertical, contour.BottomRight.Vertical);
        int topRows = Math.Clamp(checked((int)Math.Ceiling(topRadius * scale - 0.5)), 0, pixelHeight);
        int bottomRows = Math.Clamp(checked((int)Math.Ceiling(bottomRadius * scale - 0.5)), 0, pixelHeight - topRows);

        int leftRunWidth = 0;
        int leftRunY = 0;
        int leftRunHeight = 0;
        int rightRunX = 0;
        int rightRunWidth = 0;
        int rightRunY = 0;
        int rightRunHeight = 0;

        for (int y = 0; y < topRows; y++) AddRow(y);
        FinishRuns();
        for (int y = pixelHeight - bottomRows; y < pixelHeight; y++) AddRow(y);
        FinishRuns();

        if (completed.Count == 0) return;

        var attachment = new ClearAttachment
        {
            AspectMask = ImageAspectFlags.ColorBit,
            ColorAttachment = 0,
            ClearValue = new ClearValue { Color = new ClearColorValue(0, 0, 0, 0) }
        };
        fixed (ClearRect* rectangles = completed.ToArray())
            _vk.CmdClearAttachments(_commandBuffer, 1, &attachment, (uint)completed.Count, rectangles);

        void AddRow(int y)
        {
            double centreY = (y + 0.5) / scale;
            if (!contour.TryGetHorizontalSpan(centreY, out double left, out double right))
            {
                AddLeft(pixelWidth, y);
                AddRight(0, 0, y);
                return;
            }

            int insideLeft = Math.Clamp(checked((int)Math.Ceiling(left * scale - 0.5)), 0, pixelWidth);
            int insideRight = Math.Clamp(checked((int)Math.Ceiling(right * scale - 0.5)), 0, pixelWidth);
            AddLeft(insideLeft, y);
            AddRight(insideRight, pixelWidth - insideRight, y);
        }

        void AddLeft(int width, int y)
        {
            if (width == leftRunWidth && leftRunHeight > 0 && leftRunY + leftRunHeight == y)
            {
                leftRunHeight++;
                return;
            }

            FlushLeft();
            if (width <= 0) return;
            leftRunWidth = width;
            leftRunY = y;
            leftRunHeight = 1;
        }

        void AddRight(int x, int width, int y)
        {
            if (x == rightRunX && width == rightRunWidth && rightRunHeight > 0 && rightRunY + rightRunHeight == y)
            {
                rightRunHeight++;
                return;
            }

            FlushRight();
            if (width <= 0) return;
            rightRunX = x;
            rightRunWidth = width;
            rightRunY = y;
            rightRunHeight = 1;
        }

        void FinishRuns()
        {
            FlushLeft();
            FlushRight();
        }

        void FlushLeft()
        {
            if (leftRunHeight == 0) return;
            completed.Add(CreateClearRect(0, leftRunY, leftRunWidth, leftRunHeight));
            leftRunHeight = 0;
        }

        void FlushRight()
        {
            if (rightRunHeight == 0) return;
            completed.Add(CreateClearRect(rightRunX, rightRunY, rightRunWidth, rightRunHeight));
            rightRunHeight = 0;
        }

        static ClearRect CreateClearRect(int x, int y, int width, int height) => new()
        {
            Rect = new Rect2D(new Offset2D(x, y), new Extent2D((uint)width, (uint)height)),
            BaseArrayLayer = 0,
            LayerCount = 1
        };
    }

    private void RecordDrawingOperations(IReadOnlyList<VulkanDrawOperation> operations)
    {
        for (int operationIndex = 0; operationIndex < operations.Count; operationIndex++)
        {
            VulkanDrawOperation operation = operations[operationIndex];
            if (operation.Payload is VulkanOpacityGroupBegin or VulkanOpacityGroupEnd or VulkanBlurGroupBegin or VulkanBlurGroupEnd) continue;
            RecordDrawingOperation(operation);
        }
    }

    private void PrepareOpacityGroups(IReadOnlyList<VulkanOpacityGroupPlan.Item> items)
    {
        var groups = new List<VulkanOpacityGroupPlan.Group>();
        CollectOpacityGroups(items, groups);
        _paintResources.PrepareOpacityTargets(groups, _colourFormat);
    }

    private static void CollectOpacityGroups(IReadOnlyList<VulkanOpacityGroupPlan.Item> items,
        List<VulkanOpacityGroupPlan.Group> groups)
    {
        for (int itemIndex = 0; itemIndex < items.Count; itemIndex++)
        {
            VulkanOpacityGroupPlan.Item item = items[itemIndex];
            if (item.Group is not { } group) continue;
            CollectOpacityGroups(group.Items, groups);
            if (!group.VisibleBounds.IsEmpty) groups.Add(group);
        }
    }

    private void RecordOpacityGroups(IReadOnlyList<VulkanDrawOperation> operations,
        IReadOnlyList<VulkanOpacityGroupPlan.Item> items)
    {
        for (int itemIndex = 0; itemIndex < items.Count; itemIndex++)
        {
            VulkanOpacityGroupPlan.Item item = items[itemIndex];
            if (item.Group is not { Target: { } target } group) continue;
            RecordOpacityGroups(operations, group.Items);
            _paintResources.BeginOpacityTarget(target);
            try { RecordDrawingItems(operations, group.Items); }
            finally { _paintResources.EndOpacityTarget(target); }
            if (group.Blur is { } blur)
            {
                if (group.FilterXTarget is { } filterX)
                {
                    _paintResources.BeginOpacityTarget(filterX);
                    try { _paintResources.RecordBlurPass(target, filterX, blur.FilterX, horizontal: true); }
                    finally { _paintResources.EndOpacityTarget(filterX); }
                }
                if (group.FilterYTarget is { } filterY)
                {
                    VulkanPaintResources.VulkanOpacityTarget source = group.FilterXTarget ?? target;
                    _paintResources.BeginOpacityTarget(filterY);
                    try { _paintResources.RecordBlurPass(source, filterY, blur.FilterY, horizontal: false); }
                    finally { _paintResources.EndOpacityTarget(filterY); }
                }
                RecordBackdropTarget(operations, group, blur);
            }
        }
    }

    private void RecordBackdropTarget(IReadOnlyList<VulkanDrawOperation> operations,
        VulkanOpacityGroupPlan.Group group, VulkanBlurGroupBegin blur)
    {
        if (group.BackdropTarget is not { } backdropTarget) return;
        _paintResources.BeginBackdropTarget(backdropTarget, group.IsRootLevel, group.BackdropSampleBounds);
        try { RecordDrawingItems(operations, group.BackdropItems!, group.BackdropPrefixCount, skipHosted: true); }
        finally { _paintResources.EndOpacityTarget(backdropTarget); }

        if (group.BackdropXTarget is { } filterX)
        {
            _paintResources.BeginOpacityTarget(filterX);
            try { _paintResources.RecordBlurPass(backdropTarget, filterX, blur.BackdropX,
                horizontal: true, mirrorEdges: true, mirrorBounds: group.BackdropSampleBounds); }
            finally { _paintResources.EndOpacityTarget(filterX); }
        }
        if (group.BackdropYTarget is { } filterY)
        {
            VulkanPaintResources.VulkanOpacityTarget source = group.BackdropXTarget ?? backdropTarget;
            _paintResources.BeginOpacityTarget(filterY);
            try { _paintResources.RecordBlurPass(source, filterY, blur.BackdropY,
                horizontal: false, mirrorEdges: true, mirrorBounds: group.BackdropSampleBounds); }
            finally { _paintResources.EndOpacityTarget(filterY); }
        }
    }

    private void RecordDrawingItems(IReadOnlyList<VulkanDrawOperation> operations,
        IReadOnlyList<VulkanOpacityGroupPlan.Item> items, int count = -1, bool skipHosted = false)
    {
        int itemCount = count < 0 ? items.Count : Math.Min(count, items.Count);
        for (int itemIndex = 0; itemIndex < itemCount; itemIndex++)
        {
            VulkanOpacityGroupPlan.Item item = items[itemIndex];
            if (item.Group is { } group)
            {
                if (group.Target is not null) _paintResources.RecordOpacityComposite(group);
                if (group.BackdropTarget is not null)
                    _paintResources.RecordBackdropComposite(group);
            }
            else if (item.OperationIndex >= 0)
            {
                VulkanDrawOperation operation = operations[item.OperationIndex];
                if (skipHosted && operation.Payload is VulkanHostedCallback) continue;
                RecordDrawingOperation(operation);
            }
        }
    }

    private void RecordDrawingOperation(VulkanDrawOperation operation)
    {
        if (operation.Payload is VulkanHostedCallback hosted)
        {
            if (!ReferenceEquals(hosted.Registration, _hostedRegistration) || !_hostedResourcesLive)
                throw new VulkanHostedCallbackException(new InvalidOperationException("The hosted control must use this window's retained registration."));
            PixelBounds projectedBounds = VulkanPaintResources.MapPixelBounds(operation.Bounds, operation.DisplayTransform);
            PixelBounds projectedClip = VulkanPaintResources.GetProjectedClip(operation);
            if (!_paintResources.TryGetFramebufferRect(projectedClip, out Rect2D visible) || projectedBounds.IsEmpty) return;
            var viewport = new Viewport(projectedBounds.X, projectedBounds.Y,
                projectedBounds.Width, projectedBounds.Height, 0, 1);
            _vk.CmdSetViewport(_commandBuffer, 0, 1, &viewport);
            _vk.CmdSetScissor(_commandBuffer, 0, 1, &visible);
            try { hosted.Registration.Draw(new HostedVulkanDraw(_hostedResourceContext!, _commandBuffer, viewport, visible, hosted.Scale)); }
            catch (Exception error)
            {
                _hostedCallbackFailed = true;
                throw new VulkanHostedCallbackException(error);
            }
            _paintResources.BindDrawState();
        }
        else if (operation.Payload is VulkanCanvasCallback canvas)
        {
            if (!ReferenceEquals(canvas.Registration, _canvasRegistration) || _canvasWorker is null)
                throw new VulkanCanvasWorkerFailureException(new InvalidOperationException(
                    "The canvas control must use this window's offscreen registration."));
            VulkanCanvasImageLease? lease = _canvasRecordingLease;
            PixelBounds projectedClip = VulkanPaintResources.GetProjectedClip(operation);
            if (lease is null && !_canvasRecordingLeaseResolved &&
                _paintResources.TryGetFramebufferRect(projectedClip, out _) && !operation.Bounds.IsEmpty)
            {
                _canvasRecordingLeaseResolved = true;
                if (_canvasWorker.TryReserveForRecording(out VulkanCanvasImageLease reserved))
                {
                    lease = reserved;
                    _canvasRecordingLease = reserved;
                }
            }
            _paintResources.RecordCanvas(lease, operation.Bounds, projectedClip, operation.DisplayTransform, operation.RoundedClip);
        }
        else _paintResources.RecordOperation(operation);
    }
}
