using Gubb.Styling;
using Silk.NET.Vulkan;

namespace Gubb.Paint;

internal sealed class PaintVulkanDrawing
{
    internal const int CanvasWidth = 512;
    internal const int CanvasHeight = 384;
    private const int DrawBatchSize = 1024;
    private const uint White = 0x00FFFFFF;
    private readonly ClearRect[] _drawBatch = new ClearRect[DrawBatchSize];

    internal unsafe void Record(Vk vk, CommandBuffer commandBuffer, ReadOnlySpan<uint> pixels,
        ReadOnlySpan<uint> palette, Viewport viewport, Rect2D scissor)
    {
        if (pixels.Length != CanvasWidth * CanvasHeight)
            throw new ArgumentException("Paint snapshot dimensions do not match the fixed canvas.", nameof(pixels));
        if (scissor.Extent.Width == 0 || scissor.Extent.Height == 0 || viewport.Width <= 0 || viewport.Height <= 0) return;

        Rect2D canvasRect = ProjectRect(0, 0, CanvasWidth, CanvasHeight, viewport, scissor);
        if (!HasArea(canvasRect)) return;
        Clear(vk, commandBuffer, White, canvasRect);
        foreach (uint colour in palette)
            DrawColour(colour, pixels, vk, commandBuffer, viewport, scissor);
    }

    private unsafe void DrawColour(uint colour, ReadOnlySpan<uint> pixels, Vk vk, CommandBuffer commandBuffer,
        Viewport viewport, Rect2D scissor)
    {
        int batchCount = 0;
        for (int y = 0; y < CanvasHeight; y++)
        {
            int x = 0;
            while (x < CanvasWidth)
            {
                while (x < CanvasWidth && pixels[y * CanvasWidth + x] != colour) x++;
                int start = x;
                while (x < CanvasWidth && pixels[y * CanvasWidth + x] == colour) x++;
                if (start == x) continue;
                Rect2D rect = ProjectRect(start, y, x - start, 1, viewport, scissor);
                if (!HasArea(rect)) continue;
                _drawBatch[batchCount++] = new ClearRect { Rect = rect, BaseArrayLayer = 0, LayerCount = 1 };
                if (batchCount == _drawBatch.Length)
                {
                    ClearBatch(vk, commandBuffer, colour, batchCount);
                    batchCount = 0;
                }
            }
        }
        if (batchCount > 0) ClearBatch(vk, commandBuffer, colour, batchCount);
    }

    private unsafe void ClearBatch(Vk vk, CommandBuffer commandBuffer, uint colour, int count)
    {
        ClearAttachment attachment = Attachment(colour);
        fixed (ClearRect* rects = _drawBatch)
            vk.CmdClearAttachments(commandBuffer, 1, in attachment, (uint)count, rects);
    }

    private static unsafe void Clear(Vk vk, CommandBuffer commandBuffer, uint colour, Rect2D rect)
    {
        ClearAttachment attachment = Attachment(colour);
        var clearRect = new ClearRect { Rect = rect, BaseArrayLayer = 0, LayerCount = 1 };
        vk.CmdClearAttachments(commandBuffer, 1, in attachment, 1, in clearRect);
    }

    private static ClearAttachment Attachment(uint colour) => new()
    {
        AspectMask = ImageAspectFlags.ColorBit,
        ColorAttachment = 0,
        ClearValue = new ClearValue
        {
            Color = new ClearColorValue
            {
                Float32_0 = ((colour >> 16) & 0xFF) / 255f,
                Float32_1 = ((colour >> 8) & 0xFF) / 255f,
                Float32_2 = (colour & 0xFF) / 255f,
                Float32_3 = 1f
            }
        }
    };

    private static Rect2D ProjectRect(int x, int y, int width, int height, Viewport viewport, Rect2D scissor)
    {
        int left = (int)Math.Round(viewport.X + x * (double)viewport.Width / CanvasWidth, MidpointRounding.AwayFromZero);
        int top = (int)Math.Round(viewport.Y + y * (double)viewport.Height / CanvasHeight, MidpointRounding.AwayFromZero);
        int right = (int)Math.Round(viewport.X + (x + width) * (double)viewport.Width / CanvasWidth, MidpointRounding.AwayFromZero);
        int bottom = (int)Math.Round(viewport.Y + (y + height) * (double)viewport.Height / CanvasHeight, MidpointRounding.AwayFromZero);
        int clipLeft = scissor.Offset.X, clipTop = scissor.Offset.Y;
        int clipRight = clipLeft + checked((int)scissor.Extent.Width);
        int clipBottom = clipTop + checked((int)scissor.Extent.Height);
        left = Math.Max(left, clipLeft); top = Math.Max(top, clipTop);
        right = Math.Min(right, clipRight); bottom = Math.Min(bottom, clipBottom);
        if (right <= left || bottom <= top) return default;
        return new Rect2D { Offset = new Offset2D(left, top), Extent = new Extent2D((uint)(right - left), (uint)(bottom - top)) };
    }

    private static bool HasArea(Rect2D rect) => rect.Extent.Width > 0 && rect.Extent.Height > 0;

    internal static uint ToPixel(RgbColor colour) => (uint)(colour.R << 16 | colour.G << 8 | colour.B);
}
