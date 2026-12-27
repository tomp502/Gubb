using System.ComponentModel;
using System.Runtime.InteropServices;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Platform.Win32;

namespace Gubb.Hosting.Win32;

internal sealed partial class GdiDrawingContext
{
    private const long MaximumBlurSurfacePixels = 16 * 1024 * 1024;
    private const int MaximumBlurKernelRadius = 24;

    public void DrawBlurGroup(BlurGroup group, Action<IControlDrawingContext> replay)
    {
        VerifyAccess();
        ArgumentNullException.ThrowIfNull(replay);
        if (_insideControl)
            throw new InvalidOperationException("Blur groups must wrap complete control replays.");
        ValidateBlurGroup(group);

        if (group.FilterX == 0 && group.FilterY == 0 && group.BackdropX == 0 && group.BackdropY == 0 && group.Opacity == 1)
        {
            replay(this);
            return;
        }

        NativeMethods.Rect destination = GetBlurDestination(group.Bounds.Intersect(group.Clip).Intersect(_viewport));
        if (IsEmpty(destination)) return;
        CheckBlurSurfaceSize(destination);
        if (group.FilterX == 0 && group.FilterY == 0 &&
            (group.BackdropX > 0 || group.BackdropY > 0) && group.Opacity == 1 && !group.HasBackdropDescendant)
        {
            DrawBackdropOnlyGroup(group, replay, destination);
            return;
        }

        DrawFilteredGroup(group, replay, destination);
    }

    private static void ValidateBlurGroup(BlurGroup group)
    {
        if (!double.IsFinite(group.FilterX) || group.FilterX < 0 || !double.IsFinite(group.FilterY) || group.FilterY < 0 ||
            !double.IsFinite(group.BackdropX) || group.BackdropX < 0 || !double.IsFinite(group.BackdropY) || group.BackdropY < 0 ||
            !double.IsFinite(group.Opacity) || group.Opacity is < 0 or > 1)
            throw new ArgumentOutOfRangeException(nameof(group), "Blur radii must be finite and non-negative and opacity must be between zero and one.");
    }

    private NativeMethods.Rect GetBlurDestination(LogicalBounds bounds)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return default;
        NativeMethods.Rect destination = ToPixels(new LogicalBounds(bounds.X + _offsetX, bounds.Y + _offsetY,
            bounds.Width, bounds.Height));
        int clipType = NativeMethods.GetClipBox(deviceContext, out NativeMethods.Rect currentClip);
        if (clipType == 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "GetClipBox failed before drawing a blur group.");
        destination.Left = Math.Max(Math.Max(destination.Left, currentClip.Left), client.Left);
        destination.Top = Math.Max(Math.Max(destination.Top, currentClip.Top), client.Top);
        destination.Right = Math.Min(Math.Min(destination.Right, currentClip.Right), client.Right);
        destination.Bottom = Math.Min(Math.Min(destination.Bottom, currentClip.Bottom), client.Bottom);
        return destination;
    }

    private LogicalBounds PixelsToLogical(NativeMethods.Rect pixels)
    {
        double scale = _dpi / 96d;
        return new LogicalBounds(pixels.Left / scale - _offsetX, pixels.Top / scale - _offsetY,
            (pixels.Right - pixels.Left) / scale, (pixels.Bottom - pixels.Top) / scale);
    }

    private static bool IsEmpty(NativeMethods.Rect bounds) => bounds.Right <= bounds.Left || bounds.Bottom <= bounds.Top;

    private static void CheckBlurSurfaceSize(NativeMethods.Rect bounds)
    {
        long width = (long)bounds.Right - bounds.Left;
        long height = (long)bounds.Bottom - bounds.Top;
        if (width > MaximumBlurSurfacePixels || height > MaximumBlurSurfacePixels ||
            width > 0 && height > 0 && width > MaximumBlurSurfacePixels / height)
            throw new InvalidOperationException("The visible blur group exceeds the bounded GDI surface size.");
    }

    private byte[] CapturePixels(NativeMethods.Rect destination, int width, int height)
    {
        using var lease = new TransformSurfaceLease(
            GdiAlphaSurface.CreateBlank(deviceContext, width, height, _retirementOwner), _retirementOwner);
        if (!NativeMethods.GdiFlush())
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "GdiFlush failed before capturing a blur group backdrop.");
        if (!NativeMethods.BitBlt(lease.Surface.DeviceContext, 0, 0, width, height, deviceContext,
                destination.Left, destination.Top, NativeMethods.SrcCopy))
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "BitBlt failed while capturing a blur group backdrop.");
        byte[] pixels = lease.Surface.ReadPixels(width, height);
        SetOpaque(pixels);
        return pixels;
    }

    private (byte[] Black, byte[] White) RenderBlurSource(Action<IControlDrawingContext> replay,
        LogicalBounds sourceBounds, int width, int height)
    {
        using var blackLease = new TransformSurfaceLease(
            GdiAlphaSurface.CreateBlank(deviceContext, width, height, _retirementOwner), _retirementOwner);
        using var whiteLease = new TransformSurfaceLease(
            GdiAlphaSurface.CreateBlank(deviceContext, width, height, _retirementOwner), _retirementOwner);
        var childSequence = new BlurReplaySequence();
        RenderSource(blackLease.Surface, 0, sourceBounds, width, height, _dpi, replay,
            childSequence, passIndex: 0);
        RenderSource(whiteLease.Surface, 0xffffff, sourceBounds, width, height, _dpi, replay,
            childSequence, passIndex: 1);
        return (blackLease.Surface.ReadPixels(width, height), whiteLease.Surface.ReadPixels(width, height));
    }

    private void ApplyBackdropBlur(byte[] result, byte[] original, BlurGroup group,
        NativeMethods.Rect destination, int width, int height)
    {
        LogicalBounds visiblePanel = group.Panel.Bounds.Intersect(group.Bounds).Intersect(group.Clip).Intersect(_viewport);
        if (group.BackdropClip is { } backdropClip)
            visiblePanel = visiblePanel.Intersect(backdropClip);
        NativeMethods.Rect panelPixels = GetBlurDestination(visiblePanel);
        if (IsEmpty(panelPixels)) return;

        int panelWidth = panelPixels.Right - panelPixels.Left;
        int panelHeight = panelPixels.Bottom - panelPixels.Top;
        int sourceX = panelPixels.Left - destination.Left;
        int sourceY = panelPixels.Top - destination.Top;
        byte[] panel = CopyRectangle(original, width, height, sourceX, sourceY, panelWidth, panelHeight);
        byte[] blurred = BlurPixels(panel, panelWidth, panelHeight,
            BlurSigmaPixels(group.BackdropX), BlurSigmaPixels(group.BackdropY), mirror: true);

        double scale = _dpi / 96d;
        for (int y = 0; y < panelHeight; y++)
        {
            double logicalY = (panelPixels.Top + y + 0.5) / scale - _offsetY;
            if (!group.Panel.TryGetHorizontalSpan(logicalY, out double contourLeft, out double contourRight)) continue;
            for (int x = 0; x < panelWidth; x++)
            {
                double logicalX = (panelPixels.Left + x + 0.5) / scale - _offsetX;
                if (logicalX < contourLeft || logicalX >= contourRight) continue;
                int from = (y * panelWidth + x) * 4;
                int to = ((sourceY + y) * width + sourceX + x) * 4;
                result[to] = blurred[from];
                result[to + 1] = blurred[from + 1];
                result[to + 2] = blurred[from + 2];
                result[to + 3] = byte.MaxValue;
            }
        }
    }

    private void DrawBackdropOnlyGroup(BlurGroup group, Action<IControlDrawingContext> replay,
        NativeMethods.Rect destination)
    {
        int width = destination.Right - destination.Left;
        int height = destination.Bottom - destination.Top;
        byte[] backdrop = CapturePixels(destination, width, height);
        byte[] result = (byte[])backdrop.Clone();
        ApplyBackdropBlur(result, backdrop, group, destination, width, height);
        WriteGroupResult(destination, width, height, result);
        ReplayWithinDestination(replay, destination);
    }

    private void ReplayWithinDestination(Action<IControlDrawingContext> replay, NativeMethods.Rect destination)
    {
        int saved = NativeMethods.SaveDC(deviceContext);
        if (saved == 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "SaveDC failed before replaying sharp backdrop-group contents.");

        Exception? failure = null;
        try
        {
            if (NativeMethods.IntersectClipRect(deviceContext, destination.Left, destination.Top,
                    destination.Right, destination.Bottom) == 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "IntersectClipRect failed before replaying sharp backdrop-group contents.");
            replay(this);
        }
        catch (Exception error) { failure = error; }
        if (!NativeMethods.RestoreDC(deviceContext, saved))
        {
            var restoreError = new Win32Exception(Marshal.GetLastPInvokeError(), "RestoreDC failed after replaying sharp backdrop-group contents.");
            failure = failure is null ? restoreError : new AggregateException(failure, restoreError);
        }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private void DrawFilteredGroup(BlurGroup group, Action<IControlDrawingContext> replay, NativeMethods.Rect destination)
    {
        int width = destination.Right - destination.Left;
        int height = destination.Bottom - destination.Top;
        CheckBlurSurfaceSize(destination);
        byte[] original = CapturePixels(destination, width, height);
        bool preservesBackdrop = group.BackdropX > 0 || group.BackdropY > 0;
        bool blendsGroupOpacity = group.Opacity < 1;
        byte[] result = preservesBackdrop || blendsGroupOpacity ? (byte[])original.Clone() : original;
        if (preservesBackdrop)
            ApplyBackdropBlur(result, original, group, destination, width, height);

        byte[] foreground;
        if (_blurReplaySequence is { } replaySequence)
        {
            int replayIndex = replaySequence.NextIndex(_blurReplayPassIndex);
            if (_blurReplayPassIndex == 1 && replaySequence.TryGetForeground(replayIndex, out byte[] cachedForeground))
                foreground = cachedForeground;
            else
            {
                foreground = RenderFilteredForeground(group, replay, destination, width, height);
                if (_blurReplayPassIndex == 0)
                    replaySequence.StoreForeground(replayIndex, foreground, width, height);
            }
        }
        else foreground = RenderFilteredForeground(group, replay, destination, width, height);

        CompositeForeground(result, foreground);
        if (blendsGroupOpacity) ApplyGroupOpacity(result, original, group.Opacity);
        WriteGroupResult(destination, width, height, result);
    }

    private byte[] RenderFilteredForeground(BlurGroup group, Action<IControlDrawingContext> replay,
        NativeMethods.Rect destination, int width, int height)
    {
        LogicalBounds destinationBounds = PixelsToLogical(destination);
        LogicalBounds sourceBounds = group.SourceBounds is { } requestedSource
            ? Union(destinationBounds, requestedSource)
            : destinationBounds;
        NativeMethods.Rect source = ToPixels(new LogicalBounds(sourceBounds.X + _offsetX,
            sourceBounds.Y + _offsetY, sourceBounds.Width, sourceBounds.Height));
        int sourceWidth = checked(source.Right - source.Left);
        int sourceHeight = checked(source.Bottom - source.Top);
        CheckBlurSurfaceSize(source);

        LogicalBounds rasterBounds = PixelsToLogical(source);
        (byte[] blackPixels, byte[] whitePixels) = RenderBlurSource(replay, rasterBounds, sourceWidth, sourceHeight);
        byte[] foreground = RecoverPremultiplied(blackPixels, whitePixels);
        if (group.FilterX > 0 || group.FilterY > 0)
            foreground = BlurPixels(foreground, sourceWidth, sourceHeight,
                BlurSigmaPixels(group.FilterX), BlurSigmaPixels(group.FilterY), mirror: false);

        int cropX = destination.Left - source.Left;
        int cropY = destination.Top - source.Top;
        if (cropX == 0 && cropY == 0 && sourceWidth == width && sourceHeight == height)
            return foreground;
        return CopyRectangle(foreground, sourceWidth, sourceHeight, cropX, cropY, width, height);
    }

    private static LogicalBounds Union(LogicalBounds first, LogicalBounds second)
    {
        double left = Math.Min(first.X, second.X);
        double top = Math.Min(first.Y, second.Y);
        double right = Math.Max(first.Right, second.Right);
        double bottom = Math.Max(first.Bottom, second.Bottom);
        return new LogicalBounds(left, top, right - left, bottom - top);
    }

    private void WriteGroupResult(NativeMethods.Rect destination, int width, int height, byte[] pixels)
    {
        using var lease = new TransformSurfaceLease(
            GdiAlphaSurface.CreateBlank(deviceContext, width, height, _retirementOwner), _retirementOwner);
        lease.Surface.WritePixels(pixels);
        if (!NativeMethods.BitBlt(deviceContext, destination.Left, destination.Top, width, height,
                lease.Surface.DeviceContext, 0, 0, NativeMethods.SrcCopy))
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "BitBlt failed while drawing a blurred group.");
    }

    private static byte[] RecoverPremultiplied(byte[] black, byte[] white)
    {
        byte[] result = new byte[black.Length];
        for (int index = 0; index < black.Length; index += 4)
        {
            double blueAlpha = 255 - (white[index] - black[index]);
            double greenAlpha = 255 - (white[index + 1] - black[index + 1]);
            double redAlpha = 255 - (white[index + 2] - black[index + 2]);
            byte alpha = (byte)Math.Clamp(Math.Round((blueAlpha + greenAlpha + redAlpha) / 3), 0, 255);
            result[index] = (byte)Math.Min(alpha, black[index]);
            result[index + 1] = (byte)Math.Min(alpha, black[index + 1]);
            result[index + 2] = (byte)Math.Min(alpha, black[index + 2]);
            result[index + 3] = alpha;
        }
        return result;
    }

    private static void CompositeForeground(byte[] destination, byte[] foreground)
    {
        for (int index = 0; index < destination.Length; index += 4)
        {
            int inverseAlpha = 255 - foreground[index + 3];
            destination[index] = (byte)Math.Min(255, foreground[index] + (destination[index] * inverseAlpha + 127) / 255);
            destination[index + 1] = (byte)Math.Min(255, foreground[index + 1] + (destination[index + 1] * inverseAlpha + 127) / 255);
            destination[index + 2] = (byte)Math.Min(255, foreground[index + 2] + (destination[index + 2] * inverseAlpha + 127) / 255);
            destination[index + 3] = byte.MaxValue;
        }
    }

    private static void ApplyGroupOpacity(byte[] result, byte[] original, double opacity)
    {
        if (opacity >= 1) return;
        for (int index = 0; index < result.Length; index += 4)
        {
            for (int channel = 0; channel < 3; channel++)
                result[index + channel] = (byte)Math.Clamp(Math.Round(
                    original[index + channel] + (result[index + channel] - original[index + channel]) * opacity), 0, 255);
            result[index + 3] = byte.MaxValue;
        }
    }

    private static void SetOpaque(byte[] pixels)
    {
        for (int index = 3; index < pixels.Length; index += 4) pixels[index] = byte.MaxValue;
    }

    private static byte[] CopyRectangle(byte[] source, int sourceWidth, int sourceHeight,
        int x, int y, int width, int height)
    {
        if (x < 0 || y < 0 || width < 0 || height < 0 || x + width > sourceWidth || y + height > sourceHeight)
            throw new ArgumentOutOfRangeException(nameof(x));
        byte[] result = new byte[checked(width * height * 4)];
        for (int row = 0; row < height; row++)
            Buffer.BlockCopy(source, ((y + row) * sourceWidth + x) * 4, result, row * width * 4, width * 4);
        return result;
    }

    private static byte[] BlurPixels(byte[] source, int width, int height, double sigmaX, double sigmaY, bool mirror)
    {
        if (sigmaX <= 0 && sigmaY <= 0) return source;
        byte[] intermediate = BlurAxis(source, width, height, sigmaX, horizontal: true, mirror);
        return BlurAxis(intermediate, width, height, sigmaY, horizontal: false, mirror);
    }

    private static byte[] BlurAxis(byte[] source, int width, int height, double sigma,
        bool horizontal, bool mirror)
    {
        if (sigma <= 0) return source;
        if (!double.IsFinite(sigma)) throw new ArgumentOutOfRangeException(nameof(sigma));
        int length = horizontal ? width : height;
        sigma = Math.Min(sigma, length * 1024d);
        int lines = horizontal ? height : width;
        (long[] offsets, double[] weights) = CreateBlurKernel(sigma);
        byte[] result = new byte[source.Length];
        for (int line = 0; line < lines; line++)
        {
            for (int position = 0; position < length; position++)
            {
                double blue = 0, green = 0, red = 0, alpha = 0;
                for (int tap = 0; tap < offsets.Length; tap++)
                {
                    long samplePosition = position + offsets[tap];
                    if (mirror)
                        samplePosition = MirrorIndex(samplePosition, length);
                    else if (samplePosition < 0 || samplePosition >= length)
                        continue;
                    int sampleIndex = (int)samplePosition;
                    int pixel = horizontal ? (line * width + sampleIndex) * 4 : (sampleIndex * width + line) * 4;
                    double weight = weights[tap];
                    blue += source[pixel] * weight;
                    green += source[pixel + 1] * weight;
                    red += source[pixel + 2] * weight;
                    alpha += source[pixel + 3] * weight;
                }

                int outputPixel = horizontal ? (line * width + position) * 4 : (position * width + line) * 4;
                result[outputPixel] = (byte)Math.Clamp(Math.Round(blue), 0, 255);
                result[outputPixel + 1] = (byte)Math.Clamp(Math.Round(green), 0, 255);
                result[outputPixel + 2] = (byte)Math.Clamp(Math.Round(red), 0, 255);
                result[outputPixel + 3] = (byte)Math.Clamp(Math.Round(alpha), 0, 255);
            }
        }
        return result;
    }

    private double BlurSigmaPixels(double logicalSigma)
    {
        double scale = _dpi / 96d;
        return logicalSigma > double.MaxValue / scale ? double.MaxValue : logicalSigma * scale;
    }

    private static (long[] Offsets, double[] Weights) CreateBlurKernel(double sigma)
    {
        double support = sigma > double.MaxValue / 3 ? double.MaxValue : 3 * sigma;
        int sampleCount = support >= MaximumBlurKernelRadius
            ? MaximumBlurKernelRadius : Math.Max(1, (int)Math.Ceiling(support));
        double spacing = support / sampleCount;
        var offsets = new List<long>(sampleCount * 2 + 1) { 0 };
        var weights = new List<double>(sampleCount * 2 + 1) { 1 };
        for (int sample = 1; sample <= sampleCount; sample++)
        {
            long offset = Math.Max(1, (long)Math.Round(sample * spacing));
            if (offset <= offsets[^1]) continue;
            double distance = offset / sigma;
            double weight = Math.Exp(-0.5 * distance * distance);
            offsets.Add(offset);
            weights.Add(weight);
            offsets.Insert(0, -offset);
            weights.Insert(0, weight);
        }
        double totalWeight = weights.Sum();
        for (int index = 0; index < weights.Count; index++) weights[index] /= totalWeight;
        return (offsets.ToArray(), weights.ToArray());
    }

    private static int MirrorIndex(long index, int length)
    {
        if (length <= 1) return 0;
        long period = 2L * length - 2;
        long mirrored = index % period;
        if (mirrored < 0) mirrored += period;
        return (int)(mirrored < length ? mirrored : period - mirrored);
    }

}

internal sealed class BlurReplaySequence
{
    private const long MaximumCachedPixels = 16 * 1024 * 1024;
    private readonly List<byte[]> _foregrounds = [];
    private long _cachedPixels;
    private int _blackIndex;
    private int _whiteIndex;

    internal int NextIndex(int passIndex) => passIndex == 0 ? _blackIndex++ : _whiteIndex++;

    internal bool TryGetForeground(int index, out byte[] pixels)
    {
        if ((uint)index < (uint)_foregrounds.Count)
        {
            pixels = _foregrounds[index];
            return true;
        }
        pixels = [];
        return false;
    }

    internal void StoreForeground(int index, byte[] pixels, int width, int height)
    {
        long pixelCount = (long)width * height;
        if (pixelCount > MaximumCachedPixels - _cachedPixels)
            throw new InvalidOperationException("Nested blur groups exceed the bounded replay cache size.");
        if (index != _foregrounds.Count)
            throw new InvalidOperationException("Nested blur groups were captured out of drawing order.");
        _foregrounds.Add(pixels);
        _cachedPixels += pixelCount;
    }
}
