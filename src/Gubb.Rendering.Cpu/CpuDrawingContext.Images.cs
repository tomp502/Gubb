using Gubb.Assets;
using Gubb.Contracts.Hosting;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Styling;

namespace Gubb.Rendering.Cpu;

internal sealed partial class CpuDrawingContext
{
    public void DrawImage(DecodedRasterImage source, LogicalBounds bounds)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(source);
        LogicalBounds area = ToPixels(Translate(bounds, _origin.X, _origin.Y));
        DrawImagePixels(source, area, _clip.Intersect(area));
    }

    public void DrawPath(IRasterPath path, double offsetX, double offsetY, DrawingTransform? transform = null)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(path);
        path.Rasterize(_offsetX + _origin.X + offsetX, _offsetY + _origin.Y + offsetY,
            _scale, _clip,
            (image, left, top) =>
            {
                var area = new LogicalBounds(left, top, image.Width, image.Height);
                DrawImagePixels(image, area, _clip.Intersect(area));
            }, transform);
    }

    private void DrawImagePixels(DecodedRasterImage source, LogicalBounds area, LogicalBounds clip)
    {
        if (clip.Width <= 0 || clip.Height <= 0) return;

        int left = DrawingPixelEdge.Round(clip.X, 1);
        int top = DrawingPixelEdge.Round(clip.Y, 1);
        int right = DrawingPixelEdge.Round(clip.Right, 1);
        int bottom = DrawingPixelEdge.Round(clip.Bottom, 1);

        if (_roundedClips.Count == 0 && area.Width == source.Width && area.Height == source.Height)
        {
            DrawUnscaledImageRows(source, area, left, top, right, bottom);
            return;
        }

        ReadOnlySpan<byte> rgba = source.RgbaPixels;
        for (int y = top; y < bottom; y++)
        {
            if (!TryGetRoundedRowSpans(y, left, right, out RoundedRowSpans spans)) continue;
            int sourceY = Math.Clamp((int)((y + 0.5 - area.Y) / area.Height * source.Height), 0, source.Height - 1);
            int rowLeft = Math.Max(left, (int)Math.Floor(spans.MinimumLeft));
            int rowRight = Math.Min(right, (int)Math.Ceiling(spans.MaximumRight));
            for (int x = rowLeft; x < rowRight; x++)
            {
                double shapeCoverage = spans.Coverage(x);
                if (shapeCoverage <= 0) continue;
                int sourceX = Math.Clamp((int)((x + 0.5 - area.X) / area.Width * source.Width), 0, source.Width - 1);
                int index = (sourceY * source.Width + sourceX) * 4;
                byte alpha = (byte)Math.Clamp((int)Math.Round(rgba[index + 3] * shapeCoverage), 0, byte.MaxValue);
                if (alpha != 0) Blend(x, y, new(rgba[index], rgba[index + 1], rgba[index + 2]), alpha);
            }
        }
    }

    private void DrawUnscaledImageRows(DecodedRasterImage source, LogicalBounds area,
        int left, int top, int right, int bottom)
    {
        ReadOnlySpan<byte> rgba = source.RgbaPixels;
        Span<byte> pixels = _pixels.Span;
        int sourceLeft = left - (int)area.X;

        for (int y = top; y < bottom; y++)
        {
            int sourceIndex = ((y - (int)area.Y) * source.Width + sourceLeft) * 4;
            int destinationIndex = y * _stride + left * 4;

            for (int x = left; x < right; x++)
            {
                byte alpha = rgba[sourceIndex + 3];
                if (alpha == byte.MaxValue)
                {
                    pixels[destinationIndex] = rgba[sourceIndex + 2];
                    pixels[destinationIndex + 1] = rgba[sourceIndex + 1];
                    pixels[destinationIndex + 2] = rgba[sourceIndex];
                    pixels[destinationIndex + 3] = byte.MaxValue;
                }
                else if (alpha != 0)
                {
                    Blend(x, y, new(rgba[sourceIndex], rgba[sourceIndex + 1], rgba[sourceIndex + 2]), alpha);
                }

                sourceIndex += 4;
                destinationIndex += 4;
            }
        }
    }

    public void DrawImage(CapturedIcon source, LogicalBounds bounds)
    {
        VerifyDrawing();
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        LogicalBounds area = ToPixels(Translate(bounds, _origin.X, _origin.Y));
        LogicalBounds visible = _clip.Intersect(area);
        foreach (RoundedBoxContour roundedClip in _roundedClips)
            visible = visible.Intersect(roundedClip.Bounds);

        if (visible.Width <= 0 || visible.Height <= 0) return;

        int width = checked((int)area.Width);
        int height = checked((int)area.Height);
        DrawImagePixels(source.Resolve(width, height), area, visible);
    }

    public void DrawPreviewFrame(ICapturedDrawingFrame frame, double width, double height)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(frame);
        double childOffsetX = _offsetX + _origin.X;
        double childOffsetY = _offsetY + _origin.Y;
        var child = new CpuDrawingContext(_pixels, _width, _height, _stride, TextProvider,
            _scale, childOffsetX, childOffsetY, _clip);
        ShareGlyphCacheWith(child);
        child._roundedClips.AddRange(_roundedClips);
        frame.Draw(child, new LogicalBounds(0, 0, width, height));
    }
}
