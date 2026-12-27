using System.ComponentModel;
using System.Runtime.InteropServices;
using Gubb.Controls;
using Gubb.Contracts.Hosting;
using Gubb.Drawing;
using Gubb.Platform.Win32;

namespace Gubb.Hosting.Win32;

internal sealed partial class GdiDrawingContext
{
    private const int MaximumTransformSurfaceEdge = 4096;
    private const int MaximumTransformSurfacePixels = 16 * 1024 * 1024;

    public void DrawTransformed(LogicalBounds sourceInk, DisplayTransform transform, LogicalBounds hostClip,
        Action<IControlDrawingContext> replay)
    {
        VerifyAccess();
        ArgumentNullException.ThrowIfNull(replay);
        if (_insideControl)
            throw new InvalidOperationException("Transformed drawing must wrap complete control replays.");
        if (!transform.IsInvertible || !double.IsFinite(transform.TranslateX) || !double.IsFinite(transform.TranslateY)) return;

        LogicalBounds projectedInk = transform.Map(sourceInk);
        LogicalBounds requestedClip = hostClip.Intersect(projectedInk).Intersect(_viewport);
        if (requestedClip.Width <= 0 || requestedClip.Height <= 0 || sourceInk.Width <= 0 || sourceInk.Height <= 0) return;

        if (transform.ScaleX == 1 && transform.ScaleY == 1)
        {
            LogicalBounds translatedSource = transform.InverseMap(requestedClip).Intersect(sourceInk);
            if (translatedSource.Width <= 0 || translatedSource.Height <= 0) return;
            using var translated = new GdiDrawingContext(deviceContext, _dpi, client,
                familyResolver, _retirementOwner, _textProvider,
                _offsetX + transform.TranslateX, _offsetY + transform.TranslateY, translatedSource,
                _captionRasterCache, _textPreparation);
            replay(translated);
            return;
        }

        NativeMethods.Rect destination = ToPixels(new LogicalBounds(
            requestedClip.X + _offsetX, requestedClip.Y + _offsetY, requestedClip.Width, requestedClip.Height));
        int clipType = NativeMethods.GetClipBox(deviceContext, out NativeMethods.Rect currentClip);
        if (clipType == 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "GetClipBox failed before drawing a transformed control.");
        destination.Left = Math.Max(Math.Max(destination.Left, currentClip.Left), client.Left);
        destination.Top = Math.Max(Math.Max(destination.Top, currentClip.Top), client.Top);
        destination.Right = Math.Min(Math.Min(destination.Right, currentClip.Right), client.Right);
        destination.Bottom = Math.Min(Math.Min(destination.Bottom, currentClip.Bottom), client.Bottom);
        if (destination.Right <= destination.Left || destination.Bottom <= destination.Top) return;

        double logicalScale = _dpi / 96d;
        LogicalBounds visibleHost = new(destination.Left / logicalScale - _offsetX,
            destination.Top / logicalScale - _offsetY,
            (destination.Right - destination.Left) / logicalScale,
            (destination.Bottom - destination.Top) / logicalScale);
        LogicalBounds visibleSource = transform.InverseMap(visibleHost).Intersect(sourceInk);
        if (visibleSource.Width <= 0 || visibleSource.Height <= 0) return;

        (int sourceWidth, int sourceHeight, uint sourceDpi, LogicalBounds sourceBounds) =
            GetTransformSurfaceSize(visibleSource);
        using var blackLease = new TransformSurfaceLease(
            GdiAlphaSurface.CreateBlank(deviceContext, sourceWidth, sourceHeight, _retirementOwner), _retirementOwner);
        using var whiteLease = new TransformSurfaceLease(
            GdiAlphaSurface.CreateBlank(deviceContext, sourceWidth, sourceHeight, _retirementOwner), _retirementOwner);
        GdiAlphaSurface black = blackLease.Surface;
        GdiAlphaSurface white = whiteLease.Surface;
        // GDI text and shape calls do not leave usable per-pixel alpha, so recover it from black and white replays.
        RenderSource(black, 0x000000, sourceBounds, sourceWidth, sourceHeight, sourceDpi, replay,
            _blurReplaySequence, _blurReplayPassIndex);
        RenderSource(white, 0xffffff, sourceBounds, sourceWidth, sourceHeight, sourceDpi, replay,
            _blurReplaySequence, _blurReplayPassIndex);

        byte[] blackPixels = black.ReadPixels(sourceWidth, sourceHeight);
        byte[] whitePixels = white.ReadPixels(sourceWidth, sourceHeight);
        int outputWidth = destination.Right - destination.Left;
        int outputHeight = destination.Bottom - destination.Top;
        using var outputLease = new TransformSurfaceLease(
            GdiAlphaSurface.CreateBlank(deviceContext, outputWidth, outputHeight, _retirementOwner), _retirementOwner);
        GdiAlphaSurface output = outputLease.Surface;
        byte[] outputPixels = new byte[checked(outputWidth * outputHeight * 4)];
        for (int y = 0; y < outputHeight; y++)
        {
            double hostY = (destination.Top + y + 0.5) / logicalScale - _offsetY;
            for (int x = 0; x < outputWidth; x++)
            {
                double hostX = (destination.Left + x + 0.5) / logicalScale - _offsetX;
                (double sourceX, double sourceY) = transform.InverseMap(hostX, hostY);
                SamplePremultiplied(blackPixels, whitePixels, sourceWidth, sourceHeight, sourceBounds,
                    sourceDpi, sourceX, sourceY, out byte blue, out byte green, out byte red, out byte alpha);
                int index = (y * outputWidth + x) * 4;
                outputPixels[index] = blue;
                outputPixels[index + 1] = green;
                outputPixels[index + 2] = red;
                outputPixels[index + 3] = alpha;
            }
        }
        output.WritePixels(outputPixels);

        var blend = new NativeMethods.BlendFunction
        {
            Operation = 0,
            Flags = 0,
            SourceConstantAlpha = byte.MaxValue,
            AlphaFormat = 1
        };
        if (!NativeMethods.AlphaBlend(deviceContext, destination.Left, destination.Top, outputWidth, outputHeight,
                output.DeviceContext, 0, 0, outputWidth, outputHeight, blend))
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "AlphaBlend failed while drawing a transformed control.");
    }

    private (int Width, int Height, uint Dpi, LogicalBounds SourceBounds) GetTransformSurfaceSize(
        LogicalBounds visibleSource)
    {
        double maximumPixelScale = Math.Min(_dpi / 96d, Math.Min(
            MaximumTransformSurfaceEdge / visibleSource.Width,
            MaximumTransformSurfaceEdge / visibleSource.Height));
        double maximumAreaScale = Math.Sqrt(MaximumTransformSurfacePixels /
            (visibleSource.Width * visibleSource.Height));
        uint dpi = (uint)Math.Max(1, Math.Floor(96 * Math.Min(maximumPixelScale, maximumAreaScale)));
        double pixelScale;
        LogicalBounds sourcePixels;
        while (true)
        {
            pixelScale = dpi / 96d;
            sourcePixels = DrawingPixelEdge.ToPixelBoundsOutwards(visibleSource,
                _offsetX, _offsetY, pixelScale);
            bool fitsSurface = sourcePixels.Width <= MaximumTransformSurfaceEdge &&
                sourcePixels.Height <= MaximumTransformSurfaceEdge;
            if (fitsSurface || dpi == 1)
                break;

            double scaleReduction = Math.Min(MaximumTransformSurfaceEdge / sourcePixels.Width,
                MaximumTransformSurfaceEdge / sourcePixels.Height);
            uint reducedDpi = (uint)Math.Floor(dpi * scaleReduction);
            dpi = Math.Max(1, reducedDpi < dpi ? reducedDpi : dpi - 1);
        }
        var sourceBounds = new LogicalBounds(sourcePixels.X / pixelScale - _offsetX,
            sourcePixels.Y / pixelScale - _offsetY, sourcePixels.Width / pixelScale,
            sourcePixels.Height / pixelScale);
        int width = BoundedPixelDimension(sourcePixels.Width);
        int height = BoundedPixelDimension(sourcePixels.Height);
        return (width, height, dpi, sourceBounds);
    }

    private static int BoundedPixelDimension(double value) =>
        !double.IsFinite(value) || value >= MaximumTransformSurfaceEdge
            ? MaximumTransformSurfaceEdge
            : Math.Max(1, (int)Math.Ceiling(value));

    private void RenderSource(GdiAlphaSurface surface, uint background, LogicalBounds sourceBounds,
        int width, int height, uint dpi, Action<IControlDrawingContext> replay,
        BlurReplaySequence? blurReplaySequence = null, int passIndex = 0)
    {
        nint brush = NativeMethods.CreateSolidBrush(background);
        if (brush == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreateSolidBrush failed for a transformed drawing surface.");
        try
        {
            var bounds = new NativeMethods.Rect { Right = width, Bottom = height };
            if (NativeMethods.FillRect(surface.DeviceContext, in bounds, brush) == 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "FillRect failed for a transformed drawing surface.");
        }
        finally
        {
            if (!NativeMethods.DeleteObject(brush))
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "DeleteObject failed for a transformed drawing brush.");
        }

        var surfaceClient = new NativeMethods.Rect { Right = width, Bottom = height };
        using var child = new GdiDrawingContext(surface.DeviceContext, dpi, surfaceClient,
            familyResolver, _retirementOwner, _textProvider, -sourceBounds.X, -sourceBounds.Y, sourceBounds,
            _captionRasterCache, _textPreparation, blurReplaySequence, passIndex);
        replay(child);
    }

    private static void SamplePremultiplied(byte[] black, byte[] white, int width, int height,
        LogicalBounds sourceBounds, uint dpi, double sourceX, double sourceY,
        out byte blue, out byte green, out byte red, out byte alpha)
    {
        double pixelScale = dpi / 96d;
        if (sourceX >= sourceBounds.X + width / pixelScale ||
            sourceY >= sourceBounds.Y + height / pixelScale)
        {
            // At the minimum DPI, leave ink beyond the bounded source tile empty instead of repeating its last pixel.
            blue = green = red = alpha = 0;
            return;
        }

        double x = Math.Clamp((sourceX - sourceBounds.X) * pixelScale - 0.5, 0, width - 1);
        double y = Math.Clamp((sourceY - sourceBounds.Y) * pixelScale - 0.5, 0, height - 1);
        int left = (int)Math.Floor(x);
        int top = (int)Math.Floor(y);
        int right = Math.Min(left + 1, width - 1);
        int bottom = Math.Min(top + 1, height - 1);
        double blendX = Math.Clamp(x - Math.Floor(x), 0, 1);
        double blendY = Math.Clamp(y - Math.Floor(y), 0, 1);

        double blackBlue = SampleChannel(black, width, left, top, right, bottom, blendX, blendY, 0);
        double blackGreen = SampleChannel(black, width, left, top, right, bottom, blendX, blendY, 1);
        double blackRed = SampleChannel(black, width, left, top, right, bottom, blendX, blendY, 2);
        double alphaBlue = 255 - SampleDifference(black, white, width, left, top, right, bottom, blendX, blendY, 0);
        double alphaGreen = 255 - SampleDifference(black, white, width, left, top, right, bottom, blendX, blendY, 1);
        double alphaRed = 255 - SampleDifference(black, white, width, left, top, right, bottom, blendX, blendY, 2);
        int alphaValue = (int)Math.Clamp(Math.Round((alphaBlue + alphaGreen + alphaRed) / 3), 0, 255);
        alpha = (byte)alphaValue;
        blue = (byte)Math.Min(alphaValue, Math.Clamp(Math.Round(blackBlue), 0, 255));
        green = (byte)Math.Min(alphaValue, Math.Clamp(Math.Round(blackGreen), 0, 255));
        red = (byte)Math.Min(alphaValue, Math.Clamp(Math.Round(blackRed), 0, 255));
    }

    private static double SampleDifference(byte[] black, byte[] white, int width, int left, int top,
        int right, int bottom, double blendX, double blendY, int channel)
    {
        double topLeft = white[(top * width + left) * 4 + channel] - black[(top * width + left) * 4 + channel];
        double topRight = white[(top * width + right) * 4 + channel] - black[(top * width + right) * 4 + channel];
        double bottomLeft = white[(bottom * width + left) * 4 + channel] - black[(bottom * width + left) * 4 + channel];
        double bottomRight = white[(bottom * width + right) * 4 + channel] - black[(bottom * width + right) * 4 + channel];
        return (topLeft + (topRight - topLeft) * blendX) * (1 - blendY) +
            (bottomLeft + (bottomRight - bottomLeft) * blendX) * blendY;
    }

    private static double SampleChannel(byte[] pixels, int width, int left, int top, int right, int bottom,
        double blendX, double blendY, int channel)
    {
        double topLeft = pixels[(top * width + left) * 4 + channel];
        double topRight = pixels[(top * width + right) * 4 + channel];
        double bottomLeft = pixels[(bottom * width + left) * 4 + channel];
        double bottomRight = pixels[(bottom * width + right) * 4 + channel];
        return (topLeft + (topRight - topLeft) * blendX) * (1 - blendY) +
            (bottomLeft + (bottomRight - bottomLeft) * blendX) * blendY;
    }

    private sealed class TransformSurfaceLease(GdiAlphaSurface surface, GdiRenderSession retirementOwner) : IDisposable
    {
        internal GdiAlphaSurface Surface => surface;

        public void Dispose()
        {
            try { surface.Dispose(); }
            catch (Exception error)
            {
                if (!surface.IsReleased) retirementOwner.RetainAlphaSurface(surface, error);
                throw;
            }
        }
    }
}
