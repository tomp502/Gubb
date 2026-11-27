using Gubb.Drawing;
using Silk.NET.Vulkan;

namespace Gubb.Rendering.Vulkan;

internal sealed unsafe partial class VulkanRenderer
{
    private void RecordFrame(uint imageIndex, IReadOnlyList<VulkanDrawOperation> operations)
    {
        Check(_vk.ResetCommandBuffer(_commandBuffer, 0), "reset frame command buffer");
        var begin = new CommandBufferBeginInfo
        {
            SType = StructureType.CommandBufferBeginInfo,
            Flags = CommandBufferUsageFlags.OneTimeSubmitBit
        };
        Check(_vk.BeginCommandBuffer(_commandBuffer, &begin), "begin frame commands");
        _paintResources.BeginDrawing(_commandBuffer, _extent, _drawPipelines!, CollectFrameMetrics);
        _paintResources.RecordUploads();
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
        RecordOperations(operations);
        _vk.CmdEndRenderPass(_commandBuffer);
        Check(_vk.EndCommandBuffer(_commandBuffer), "end frame commands");
    }

    private void RecordOperations(IReadOnlyList<VulkanDrawOperation> operations)
    {
        foreach (var operation in operations)
        {
            if (operation is VulkanHostedCallback hosted)
            {
                if (!ReferenceEquals(hosted.Registration, _hostedRegistration) || !_hostedResourcesLive)
                    throw new VulkanHostedCallbackException(new InvalidOperationException("The hosted control must use this window's retained registration."));
                if (!_paintResources.TryGetFramebufferRect(hosted.Clip, out Rect2D visible) || hosted.Bounds.IsEmpty) continue;
                var viewport = new Viewport(hosted.Bounds.X, hosted.Bounds.Y, hosted.Bounds.Width, hosted.Bounds.Height, 0, 1);
                _vk.CmdSetViewport(_commandBuffer, 0, 1, &viewport);
                _vk.CmdSetScissor(_commandBuffer, 0, 1, &visible);
                try { hosted.Registration.Draw(new HostedVulkanDraw(_hostedResourceContext!, _commandBuffer, viewport, visible, hosted.Scale)); }
                catch (Exception error)
                {
                    _hostedCallbackFailed = true;
                    throw new VulkanHostedCallbackException(error);
                }
                // Application state is cooperative; restore everything the later UI draws use.
                // Each ordinary operation supplies its own scissor and complete push constants.
                _paintResources.BindDrawState();
            }
            else if (operation is VulkanCanvasCallback canvas)
            {
                if (!ReferenceEquals(canvas.Registration, _canvasRegistration) || _canvasWorker is null)
                    throw new VulkanCanvasWorkerFailureException(new InvalidOperationException(
                        "The canvas control must use this window's offscreen registration."));
                VulkanCanvasImageLease? lease = _canvasRecordingLease;
                if (lease is null && _paintResources.TryGetFramebufferRect(canvas.Clip, out _)
                    && !canvas.Bounds.IsEmpty && _canvasWorker.TryReserveForRecording(out VulkanCanvasImageLease reserved))
                {
                    lease = reserved;
                    _canvasRecordingLease = reserved;
                }
                _paintResources.RecordCanvas(lease, canvas.Bounds, canvas.Clip);
            }
            else _paintResources.RecordOperation(operation);
        }
    }
}
