using System.Diagnostics;
using Gubb.Controls;
using Gubb.Hosting.Vulkan;
using Gubb.Layout;
using Silk.NET.Vulkan;

namespace Gubb.LiveDashboard;

internal sealed class MotionMarker
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _frozenPhase;
    internal HostedVulkanControl Control { get; }
    internal bool Enabled
    {
        get => Control.ContinuousRendering;
        set
        {
            if (Control.ContinuousRendering == value) return;
            if (!value) _frozenPhase = Phase();
            Control.ContinuousRendering = value;
            Control.RequestRedraw();
        }
    }
    internal MotionMarker()
    {
        Control = new HostedVulkanControl(_ => { }, Draw, _ => { }) { ContinuousRendering = true };
    }
    private unsafe void Draw(VulkanDrawContext context)
    {
        Rect2D clip = context.Scissor;
        Viewport viewport = context.Viewport;
        if (clip.Extent.Width == 0 || clip.Extent.Height == 0 || viewport.Width <= 0 || viewport.Height <= 0) return;
        double phase = Phase();
        int runway = Math.Min(120, Math.Max(0, (int)viewport.Width - 10));
        int localX = (int)Math.Round(phase * runway);
        int left = Math.Max(clip.Offset.X, (int)viewport.X + localX);
        int top = Math.Max(clip.Offset.Y, (int)viewport.Y + 4);
        int right = Math.Min(clip.Offset.X + (int)clip.Extent.Width, (int)viewport.X + localX + 8);
        int bottom = Math.Min(clip.Offset.Y + (int)clip.Extent.Height, (int)viewport.Y + 12);
        if (right <= left || bottom <= top) return;
        var attachment = new ClearAttachment { AspectMask = ImageAspectFlags.ColorBit, ColorAttachment = 0,
            ClearValue = new ClearValue { Color = new ClearColorValue { Float32_0 = 0.02f, Float32_1 = 0.48f, Float32_2 = 0.82f, Float32_3 = 1 } } };
        var rect = new ClearRect { Rect = new Rect2D(new Offset2D(left, top), new Extent2D((uint)(right-left), (uint)(bottom-top))), BaseArrayLayer = 0, LayerCount = 1 };
        context.Resources.Api.CmdClearAttachments(context.CommandBuffer, 1, in attachment, 1, in rect);
    }
    private double Phase() => Control.ContinuousRendering ? (_clock.Elapsed.TotalSeconds % 2) / 2 : _frozenPhase;
}