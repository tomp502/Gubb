using System.Runtime.InteropServices;
using Gubb.Controls;
using Gubb.Contracts.Hosting;
using Gubb.Drawing;

namespace Gubb.Rendering.Cpu;

internal sealed partial class CpuDrawingContext
{
    private const long MaximumEffectPixels = 16 * 1024 * 1024;
    private const int MaximumBlurSteps = 24;

    public void DrawOpacityGroup(LogicalBounds bounds, double opacity, Action replay)
    {
        VerifyAccess();
        ArgumentNullException.ThrowIfNull(replay);
        if (_insideControl) throw new InvalidOperationException("Opacity groups must wrap complete control replays.");
        if (!double.IsFinite(opacity) || opacity < 0 || opacity > 1)
            throw new ArgumentOutOfRangeException(nameof(opacity));
        if (opacity == 0) return;
        if (opacity == 1)
        {
            replay();
            return;
        }

        if (!TryReplayIntoGroupLayer(bounds, replay, out byte[] layer, out PixelRectangle rectangle)) return;
        Composite(layer, rectangle, opacity);
    }

    public void DrawClippedGroup(LogicalBounds bounds, ShapeContour contour, Action replay)
    {
        VerifyAccess();
        ArgumentNullException.ThrowIfNull(contour);
        ArgumentNullException.ThrowIfNull(replay);
        if (_insideControl)
            throw new InvalidOperationException("Clipped groups must wrap complete control replays.");
        if (bounds.Width <= 0 || bounds.Height <= 0) return;

        if (!TryReplayIntoGroupLayer(bounds, replay, out byte[] layer, out PixelRectangle rectangle)) return;

        ShapeContour pixelContour = contour.Map(_scale, _scale, _offsetX * _scale, _offsetY * _scale);
        Composite(layer, rectangle, 1, pixelContour);
    }

    public void DrawBlurGroup(BlurGroup group, Action<IControlDrawingContext> replay)
    {
        VerifyAccess();
        ArgumentNullException.ThrowIfNull(replay);
        if (_insideControl) throw new InvalidOperationException("Blur groups must wrap complete control replays.");
        ValidateBlurGroup(group);
        if (group.Opacity == 0) return;
        if (group.FilterX == 0 && group.FilterY == 0 && group.BackdropX == 0 && group.BackdropY == 0 &&
            group.Opacity == 1)
        {
            replay(this);
            return;
        }

        if (!TryGetForegroundRectangle(group, out PixelRectangle rectangle)) return;
        PixelRectangle sourceRectangle = rectangle;
        if ((group.FilterX > 0 || group.FilterY > 0) && group.BackdropX == 0 && group.BackdropY == 0 &&
            group.SourceBounds is { } sourceBounds &&
            TryGetPixelRectangle(ToPixels(sourceBounds), out PixelRectangle requestedSource))
            sourceRectangle = requestedSource;

        LogicalBounds backdropPanel = group.Panel.Bounds.Intersect(group.Clip);
        if (group.BackdropClip is { } backdropClip) backdropPanel = backdropPanel.Intersect(backdropClip);
        bool hasBackdrop = (group.BackdropX > 0 || group.BackdropY > 0) &&
            ToPixelRectangle(backdropPanel).Intersect(rectangle) is { IsEmpty: false };
        byte[] parent = hasBackdrop ? CopyPixels(rectangle) : [];
        byte[] foreground = new byte[checked(sourceRectangle.Width * sourceRectangle.Height * 4)];
        ReplayIntoLayer(foreground, sourceRectangle, () => replay(this));
        if (group.FilterX > 0 || group.FilterY > 0)
            foreground = BlurPixels(foreground, sourceRectangle.Width, sourceRectangle.Height,
                BlurSigmaPixels(group.FilterX), BlurSigmaPixels(group.FilterY), mirror: false);
        if (sourceRectangle != rectangle)
            foreground = CropPixels(foreground, sourceRectangle, rectangle);
        if (!hasBackdrop)
        {
            Composite(foreground, rectangle, group.Opacity);
            return;
        }

        byte[] blurredParent = (byte[])parent.Clone();
        ApplyBackdropBlur(blurredParent, rectangle, group, parent);
        CompositeBackdropGroup(foreground, parent, blurredParent, rectangle, group);
    }

    public void DrawTransformed(LogicalBounds sourceInk, DisplayTransform transform, LogicalBounds hostClip,
        Action<IControlDrawingContext> replay)
    {
        VerifyAccess();
        ArgumentNullException.ThrowIfNull(replay);
        if (_insideControl) throw new InvalidOperationException("Transformed drawing must wrap complete control replays.");
        if (!transform.IsInvertible || !double.IsFinite(transform.TranslateX) || !double.IsFinite(transform.TranslateY) ||
            sourceInk.Width <= 0 || sourceInk.Height <= 0) return;

        LogicalBounds logicalViewport = new(_viewportClip.X / _scale - _offsetX,
            _viewportClip.Y / _scale - _offsetY,
            _viewportClip.Width / _scale, _viewportClip.Height / _scale);
        LogicalBounds projected = transform.Map(sourceInk).Intersect(hostClip).Intersect(logicalViewport);
        if (projected.Width <= 0 || projected.Height <= 0) return;
        LogicalBounds destination = ToPixels(projected).Intersect(_viewportClip);

        if (TryGetIntegralPixelTranslation(transform, out double translatedOffsetX, out double translatedOffsetY))
        {
            if (!TryGetPixelRectangle(destination, out PixelRectangle directOutput, enforceEffectLimit: false)) return;
            DrawIntegralPixelTranslation(directOutput, translatedOffsetX, translatedOffsetY, replay);
            return;
        }

        if (!TryGetPixelRectangle(destination, out PixelRectangle output)) return;

        LogicalBounds visibleSourceInk = transform.InverseMap(projected).Intersect(sourceInk);
        LogicalBounds sourcePixels = DrawingPixelEdge.ToPixelBoundsOutwards(visibleSourceInk, _offsetX, _offsetY, _scale);
        if (!TryGetPixelRectangle(sourcePixels, out PixelRectangle source)) return;
        byte[] sourceLayer = new byte[checked(source.Width * source.Height * 4)];
        var child = new CpuDrawingContext(sourceLayer, source.Width, source.Height, source.Width * 4,
            TextProvider, _scale, _offsetX - source.X / _scale, _offsetY - source.Y / _scale,
            new LogicalBounds(0, 0, source.Width, source.Height));
        ShareGlyphCacheWith(child);
        replay(child);

        byte[] transformed = new byte[checked(output.Width * output.Height * 4)];
        for (int y = 0; y < output.Height; y++)
        {
            double hostY = (output.Y + y + 0.5) / _scale - _offsetY;
            for (int x = 0; x < output.Width; x++)
            {
                double hostX = (output.X + x + 0.5) / _scale - _offsetX;
                (double sourceX, double sourceY) = transform.InverseMap(hostX, hostY);
                double sampleX = (sourceX + _offsetX) * _scale - source.X - 0.5;
                double sampleY = (sourceY + _offsetY) * _scale - source.Y - 0.5;
                SampleBilinear(sourceLayer, source.Width, source.Height, sampleX, sampleY,
                    transformed, (y * output.Width + x) * 4);
            }
        }
        Composite(transformed, output, 1);
    }

    private bool TryGetIntegralPixelTranslation(DisplayTransform transform, out double offsetX, out double offsetY)
    {
        offsetX = _offsetX;
        offsetY = _offsetY;
        if (transform.ScaleX != 1 || transform.ScaleY != 1) return false;

        double pixelX = transform.TranslateX * _scale;
        double pixelY = transform.TranslateY * _scale;
        if (!double.IsFinite(pixelX) || !double.IsFinite(pixelY) ||
            Math.Abs(pixelX) > int.MaxValue || Math.Abs(pixelY) > int.MaxValue ||
            pixelX != Math.Round(pixelX) || pixelY != Math.Round(pixelY))
            return false;

        offsetX += transform.TranslateX;
        offsetY += transform.TranslateY;
        return double.IsFinite(offsetX) && double.IsFinite(offsetY);
    }

    private void DrawIntegralPixelTranslation(PixelRectangle output, double offsetX, double offsetY,
        Action<IControlDrawingContext> replay)
    {
        double previousOffsetX = _offsetX;
        double previousOffsetY = _offsetY;
        LogicalBounds previousViewportClip = _viewportClip;
        LogicalBounds previousOrigin = _origin;
        LogicalBounds previousClip = _clip;
        bool previousInsideControl = _insideControl;

        try
        {
            _offsetX = offsetX;
            _offsetY = offsetY;
            _viewportClip = new LogicalBounds(output.X, output.Y, output.Width, output.Height);
            _origin = default;
            _clip = default;
            _insideControl = false;
            replay(this);
        }
        finally
        {
            _offsetX = previousOffsetX;
            _offsetY = previousOffsetY;
            _viewportClip = previousViewportClip;
            _origin = previousOrigin;
            _clip = previousClip;
            _insideControl = previousInsideControl;
        }
    }

    private void ReplayIntoLayer(byte[] layer, PixelRectangle rectangle, Action replay)
    {
        Memory<byte> previousPixels = _pixels;
        int previousWidth = _width;
        int previousHeight = _height;
        int previousStride = _stride;
        double previousOffsetX = _offsetX;
        double previousOffsetY = _offsetY;
        LogicalBounds previousViewportClip = _viewportClip;
        LogicalBounds previousOrigin = _origin;
        LogicalBounds previousClip = _clip;
        List<RoundedBoxContour> previousRoundedClips = [.. _roundedClips];
        bool previousInsideControl = _insideControl;

        try
        {
            _pixels = layer;
            _width = rectangle.Width;
            _height = rectangle.Height;
            _stride = checked(rectangle.Width * 4);
            _offsetX -= rectangle.X / _scale;
            _offsetY -= rectangle.Y / _scale;
            _viewportClip = new LogicalBounds(0, 0, rectangle.Width, rectangle.Height);
            _origin = default;
            _clip = default;
            _insideControl = false;
            _roundedClips.Clear();
            var shift = new DisplayTransform(1, 1, -rectangle.X, -rectangle.Y);
            foreach (RoundedBoxContour contour in previousRoundedClips)
                _roundedClips.Add(contour.Map(shift));
            replay();
        }
        finally
        {
            _pixels = previousPixels;
            _width = previousWidth;
            _height = previousHeight;
            _stride = previousStride;
            _offsetX = previousOffsetX;
            _offsetY = previousOffsetY;
            _viewportClip = previousViewportClip;
            _origin = previousOrigin;
            _clip = previousClip;
            _insideControl = previousInsideControl;
            _roundedClips.Clear();
            _roundedClips.AddRange(previousRoundedClips);
        }
    }

    private bool TryReplayIntoGroupLayer(LogicalBounds bounds, Action replay, out byte[] layer,
        out PixelRectangle rectangle)
    {
        LogicalBounds destination = ToPixels(bounds).Intersect(_viewportClip);
        if (!TryGetPixelRectangle(destination, out rectangle))
        {
            layer = [];
            return false;
        }

        layer = new byte[checked(rectangle.Width * rectangle.Height * 4)];
        ReplayIntoLayer(layer, rectangle, replay);
        return true;
    }

    private void ApplyBackdropBlur(byte[] targetPixels, PixelRectangle destination, BlurGroup group,
        byte[] capturedBackdrop)
    {
        LogicalBounds panelBounds = group.Panel.Bounds.Intersect(group.Clip);
        if (group.BackdropClip is { } backdropClip) panelBounds = panelBounds.Intersect(backdropClip);
        PixelRectangle panel = ToPixelRectangle(panelBounds).Intersect(destination);
        if (panel.IsEmpty) return;
        byte[] backdrop = CropPixels(capturedBackdrop, destination, panel);
        byte[] blurred = BlurPixels(backdrop, panel.Width, panel.Height,
            BlurSigmaPixels(group.BackdropX), BlurSigmaPixels(group.BackdropY), mirror: true);

        for (int y = 0; y < panel.Height; y++)
        {
            double logicalY = (panel.Y + y + 0.5) / _scale - _offsetY;
            if (!group.Panel.TryGetHorizontalSpan(logicalY, out double left, out double right)) continue;
            for (int x = 0; x < panel.Width; x++)
            {
                double logicalX = (panel.X + x + 0.5) / _scale - _offsetX;
                if (logicalX < left || logicalX >= right) continue;
                int source = (y * panel.Width + x) * 4;
                int target = (panel.Y + y - destination.Y) * destination.Width * 4 +
                    (panel.X + x - destination.X) * 4;
                blurred.AsSpan(source, 4).CopyTo(targetPixels.AsSpan(target, 4));
            }
        }
    }

    private byte[] CopyPixels(PixelRectangle rectangle)
    {
        byte[] copy = new byte[checked(rectangle.Width * rectangle.Height * 4)];
        for (int y = 0; y < rectangle.Height; y++)
            _pixels.Span.Slice((rectangle.Y + y) * _stride + rectangle.X * 4, rectangle.Width * 4)
                .CopyTo(copy.AsSpan(y * rectangle.Width * 4));

        for (int y = 0; y < rectangle.Height; y++)
        {
            int pixelY = rectangle.Y + y;
            if (!TryGetRoundedRowSpans(pixelY, rectangle.X, rectangle.X + rectangle.Width,
                    out RoundedRowSpans spans))
            {
                copy.AsSpan(y * rectangle.Width * 4, rectangle.Width * 4).Clear();
                continue;
            }

            for (int x = 0; x < rectangle.Width; x++)
            {
                double coverage = spans.Coverage(rectangle.X + x);
                if (coverage >= 1) continue;
                int index = (y * rectangle.Width + x) * 4;
                for (int channel = 0; channel < 4; channel++)
                    copy[index + channel] = ScaleCoverage(copy[index + channel], coverage);
            }
        }
        return copy;
    }

    private static byte[] CropPixels(byte[] source, PixelRectangle sourceRectangle, PixelRectangle crop)
    {
        byte[] result = new byte[checked(crop.Width * crop.Height * 4)];
        int sourceX = crop.X - sourceRectangle.X;
        int sourceY = crop.Y - sourceRectangle.Y;
        for (int y = 0; y < crop.Height; y++)
            source.AsSpan(((sourceY + y) * sourceRectangle.Width + sourceX) * 4, crop.Width * 4)
                .CopyTo(result.AsSpan(y * crop.Width * 4));
        return result;
    }

    private bool TryGetForegroundRectangle(BlurGroup group, out PixelRectangle rectangle)
    {
        LogicalBounds visibleBounds = group.Bounds.Intersect(group.Clip);
        return TryGetPixelRectangle(ToPixels(visibleBounds).Intersect(_viewportClip), out rectangle);
    }

    private void Composite(byte[] source, PixelRectangle rectangle, double opacity, ShapeContour? contour = null)
    {
        Span<byte> destination = _pixels.Span;
        ReadOnlySpan<byte> mask = contour is null ? [] : contour.GetCoverageMask(
            rectangle.X, rectangle.Y, rectangle.Width, rectangle.Height).Span;

        for (int row = 0; row < rectangle.Height; row++)
        {
            int pixelY = rectangle.Y + row;
            if (!TryGetRoundedRowSpans(pixelY, rectangle.X, rectangle.X + rectangle.Width,
                    out RoundedRowSpans spans)) continue;

            for (int x = 0; x < rectangle.Width; x++)
            {
                int pixel = row * rectangle.Width + x;
                double coverage = spans.Coverage(rectangle.X + x);
                if (!mask.IsEmpty) coverage *= mask[pixel] / 255d;
                if (coverage <= 0) continue;

                double sourceOpacity = opacity * coverage;
                int from = pixel * 4;
                int to = pixelY * _stride + (rectangle.X + x) * 4;
                int alpha = (int)Math.Round(source[from + 3] * sourceOpacity);
                int inverse = 255 - alpha;
                destination[to] = (byte)Math.Min(255, (int)Math.Round(source[from] * sourceOpacity) +
                    (destination[to] * inverse + 127) / 255);
                destination[to + 1] = (byte)Math.Min(255, (int)Math.Round(source[from + 1] * sourceOpacity) +
                    (destination[to + 1] * inverse + 127) / 255);
                destination[to + 2] = (byte)Math.Min(255, (int)Math.Round(source[from + 2] * sourceOpacity) +
                    (destination[to + 2] * inverse + 127) / 255);
                destination[to + 3] = (byte)Math.Min(255, alpha + (destination[to + 3] * inverse + 127) / 255);
            }
        }
    }

    private void CompositeBackdropGroup(byte[] foreground, byte[] parent, byte[] blurredParent,
        PixelRectangle rectangle, BlurGroup group)
    {
        Span<byte> destination = _pixels.Span;
        for (int y = 0; y < rectangle.Height; y++)
        {
            double logicalY = (rectangle.Y + y + 0.5) / _scale - _offsetY;
            int pixelY = rectangle.Y + y;
            if (!TryGetRoundedRowSpans(pixelY, rectangle.X, rectangle.X + rectangle.Width,
                    out RoundedRowSpans spans)) continue;
            for (int x = 0; x < rectangle.Width; x++)
            {
                double coverage = spans.Coverage(rectangle.X + x);
                if (coverage <= 0) continue;
                int index = (y * rectangle.Width + x) * 4;
                int target = pixelY * _stride + (rectangle.X + x) * 4;
                bool insidePanel = group.Panel.TryGetHorizontalSpan(logicalY, out double left, out double right) &&
                    (rectangle.X + x + 0.5) / _scale - _offsetX >= left &&
                    (rectangle.X + x + 0.5) / _scale - _offsetX < right;
                if (insidePanel && group.BackdropClip is { } backdropClip)
                {
                    double logicalX = (rectangle.X + x + 0.5) / _scale - _offsetX;
                    insidePanel = logicalX >= backdropClip.X && logicalX < backdropClip.Right &&
                        logicalY >= backdropClip.Y && logicalY < backdropClip.Bottom;
                }
                int foregroundAlpha = foreground[index + 3];
                if (insidePanel)
                {
                    for (int channel = 0; channel < 4; channel++)
                    {
                        double foregroundOverBlurred = foreground[index + channel] +
                            blurredParent[index + channel] * (1 - foregroundAlpha / 255d);
                        double output = parent[index + channel] * (1 - group.Opacity) +
                            foregroundOverBlurred * group.Opacity;
                        destination[target + channel] = (byte)Math.Clamp((int)Math.Round(
                            parent[index + channel] * (1 - coverage) + output * coverage), 0, 255);
                    }
                    continue;
                }

                for (int channel = 0; channel < 4; channel++)
                {
                    double output = foreground[index + channel] * group.Opacity + parent[index + channel] *
                        (1 - foregroundAlpha / 255d * group.Opacity);
                    destination[target + channel] = (byte)Math.Clamp((int)Math.Round(
                        parent[index + channel] * (1 - coverage) + output * coverage), 0, 255);
                }
            }
        }
    }

    private PixelRectangle ToPixelRectangle(LogicalBounds bounds)
    {
        LogicalBounds pixels = ToPixels(bounds);
        return new(DrawingPixelEdge.Round(pixels.X, 1), DrawingPixelEdge.Round(pixels.Y, 1),
            Math.Max(0, DrawingPixelEdge.Round(pixels.Right, 1) - DrawingPixelEdge.Round(pixels.X, 1)),
            Math.Max(0, DrawingPixelEdge.Round(pixels.Bottom, 1) - DrawingPixelEdge.Round(pixels.Y, 1)));
    }

    private static bool TryGetPixelRectangle(LogicalBounds bounds, out PixelRectangle rectangle,
        bool enforceEffectLimit = true)
    {
        int left = DrawingPixelEdge.Round(bounds.X, 1);
        int top = DrawingPixelEdge.Round(bounds.Y, 1);
        int right = DrawingPixelEdge.Round(bounds.Right, 1);
        int bottom = DrawingPixelEdge.Round(bounds.Bottom, 1);
        long width = (long)right - left;
        long height = (long)bottom - top;
        if (width <= 0 || height <= 0)
        {
            rectangle = default;
            return false;
        }
        if (width > int.MaxValue || height > int.MaxValue ||
            enforceEffectLimit && width * height > MaximumEffectPixels)
            throw new InvalidOperationException("The visible CPU drawing effect exceeds the bounded surface size.");
        rectangle = new(left, top, (int)width, (int)height);
        return true;
    }

    private static void ValidateBlurGroup(BlurGroup group)
    {
        if (!double.IsFinite(group.FilterX) || group.FilterX < 0 || !double.IsFinite(group.FilterY) || group.FilterY < 0 ||
            !double.IsFinite(group.BackdropX) || group.BackdropX < 0 || !double.IsFinite(group.BackdropY) || group.BackdropY < 0 ||
            !double.IsFinite(group.Opacity) || group.Opacity < 0 || group.Opacity > 1)
            throw new ArgumentOutOfRangeException(nameof(group));
    }

    private double BlurSigmaPixels(double logicalSigma) =>
        logicalSigma > double.MaxValue / _scale ? double.MaxValue : logicalSigma * _scale;

    private static byte[] BlurPixels(byte[] source, int width, int height, double sigmaX, double sigmaY, bool mirror)
    {
        byte[] horizontal = BlurAxis(source, width, height, sigmaX, true, mirror);
        return BlurAxis(horizontal, width, height, sigmaY, false, mirror);
    }

    private static byte[] BlurAxis(byte[] source, int width, int height, double sigma, bool horizontal, bool mirror)
    {
        if (sigma <= 0) return source;
        if (!double.IsFinite(sigma)) throw new ArgumentOutOfRangeException(nameof(sigma));
        int length = horizontal ? width : height;
        sigma = Math.Min(sigma, length * 1024d);
        double support = Math.Min(sigma * 3, double.MaxValue / 2);
        int steps = Math.Min(MaximumBlurSteps, Math.Max(1, (int)Math.Ceiling(Math.Min(support, MaximumBlurSteps))));
        var offsets = new List<long> { 0 };
        var weights = new List<double> { 1 };
        for (int step = 1; step <= steps; step++)
        {
            long offset = Math.Max(1, (long)Math.Min(long.MaxValue, Math.Round(step * support / steps)));
            if (offset <= offsets[^1]) continue;
            double weight = Math.Exp(-0.5 * Math.Pow(offset / sigma, 2));
            offsets.Insert(0, -offset);
            weights.Insert(0, weight);
            offsets.Add(offset);
            weights.Add(weight);
        }
        double total = weights.Sum();
        for (int i = 0; i < weights.Count; i++) weights[i] /= total;

        return ConvolveBlurAxis(source, width, height, CollectionsMarshal.AsSpan(offsets),
            CollectionsMarshal.AsSpan(weights), horizontal, mirror);
    }

    internal static byte[] ConvolveBlurAxis(byte[] source, int width, int height, ReadOnlySpan<long> offsets,
        ReadOnlySpan<double> weights, bool horizontal, bool mirror)
    {
        int length = horizontal ? width : height;
        byte[] result = new byte[source.Length];
        int lineCount = horizontal ? height : width;
        for (int line = 0; line < lineCount; line++)
        {
            for (int position = 0; position < length; position++)
            {
                double blue = 0;
                double green = 0;
                double red = 0;
                double alpha = 0;
                for (int tap = 0; tap < offsets.Length; tap++)
                {
                    long samplePosition = position + offsets[tap];
                    if (mirror)
                        samplePosition = MirrorIndex(samplePosition, length);
                    else if (samplePosition < 0 || samplePosition >= length)
                        continue;
                    int sampleIndex = (int)samplePosition;
                    int index = horizontal ? (line * width + sampleIndex) * 4 : (sampleIndex * width + line) * 4;
                    double weight = weights[tap];
                    blue += source[index] * weight;
                    green += source[index + 1] * weight;
                    red += source[index + 2] * weight;
                    alpha += source[index + 3] * weight;
                }
                int output = horizontal ? (line * width + position) * 4 : (position * width + line) * 4;
                result[output] = (byte)Math.Clamp(Math.Round(blue), 0, 255);
                result[output + 1] = (byte)Math.Clamp(Math.Round(green), 0, 255);
                result[output + 2] = (byte)Math.Clamp(Math.Round(red), 0, 255);
                result[output + 3] = (byte)Math.Clamp(Math.Round(alpha), 0, 255);
            }
        }
        return result;
    }

    private static int MirrorIndex(long index, int length)
    {
        if (length <= 1) return 0;
        long period = 2L * length - 2;
        long mirrored = index % period;
        if (mirrored < 0) mirrored += period;
        return (int)(mirrored < length ? mirrored : period - mirrored);
    }

    private static void SampleBilinear(byte[] source, int width, int height, double x, double y,
        byte[] destination, int destinationIndex)
    {
        if (x < -1 || y < -1 || x > width || y > height) return;
        x = Math.Clamp(x, 0, width - 1);
        y = Math.Clamp(y, 0, height - 1);
        int left = (int)Math.Floor(x);
        int top = (int)Math.Floor(y);
        int right = Math.Min(left + 1, width - 1);
        int bottom = Math.Min(top + 1, height - 1);
        double blendX = x - left;
        double blendY = y - top;
        for (int channel = 0; channel < 4; channel++)
        {
            double upper = source[(top * width + left) * 4 + channel] * (1 - blendX) +
                source[(top * width + right) * 4 + channel] * blendX;
            double lower = source[(bottom * width + left) * 4 + channel] * (1 - blendX) +
                source[(bottom * width + right) * 4 + channel] * blendX;
            destination[destinationIndex + channel] = (byte)Math.Clamp((int)Math.Round(upper * (1 - blendY) + lower * blendY), 0, 255);
        }
    }

    private readonly record struct PixelRectangle(int X, int Y, int Width, int Height)
    {
        internal bool IsEmpty => Width <= 0 || Height <= 0;

        internal PixelRectangle Intersect(PixelRectangle other)
        {
            int left = Math.Max(X, other.X);
            int top = Math.Max(Y, other.Y);
            int right = Math.Min(X + Width, other.X + other.Width);
            int bottom = Math.Min(Y + Height, other.Y + other.Height);
            return new(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
        }
    }
}
