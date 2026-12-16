using System.ComponentModel;
using System.Runtime.InteropServices;
using Gubb.Assets;
using Gubb.Controls;
using Gubb.Platform.Win32;

namespace Gubb.Hosting.Win32;

internal sealed partial class GdiDrawingContext
{
    public bool SupportsRasterImages => true;

    public void DrawImage(DecodedRasterImage source, LogicalBounds bounds)
    {
        VerifyDrawing();
        ArgumentNullException.ThrowIfNull(source);
        if (_emptyClip || bounds.Width <= 0 || bounds.Height <= 0) return;
        NativeMethods.Rect destination = ToLocalPixels(bounds);
        if (!Intersects(destination, _activeClip)) return;
        if (_captionRasterCache is not null)
        {
            GdiAlphaSurface? retained = _captionRasterCache.Get(deviceContext, source, _retirementOwner);
            if (retained is null) return;
            Blend(retained.DeviceContext, destination, source.Width, source.Height, (byte)255);
            return;
        }

        ReadOnlySpan<byte> sourcePixels = source.RgbaPixels;
        bool hasAlpha = false;
        for (int i = 3; i < sourcePixels.Length; i += 4)
            if (sourcePixels[i] != 0) { hasAlpha = true; break; }
        if (!hasAlpha) return;

        GdiAlphaSurface surface = GdiAlphaSurface.CreateImage(deviceContext, source, _retirementOwner);
        Exception? failure = null;
        try { Blend(surface.DeviceContext, destination, source.Width, source.Height, (byte)255); }
        catch (Exception error) { failure = error; }
        try { surface.Dispose(); }
        catch (Exception cleanupError)
        {
            if (!surface.IsReleased) _retirementOwner.RetainAlphaSurface(surface);
            failure = failure is null ? cleanupError : new AggregateException(failure, cleanupError);
        }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    public void DrawImage(CapturedIcon source, LogicalBounds bounds)
    {
        VerifyDrawing();
        if (_emptyClip || bounds.Width <= 0 || bounds.Height <= 0) return;
        NativeMethods.Rect destination = ToLocalPixels(bounds);
        if (!Intersects(destination, _activeClip)) return;
        long width = (long)destination.Right - destination.Left;
        long height = (long)destination.Bottom - destination.Top;
        if (width <= 0 || height <= 0 || width > int.MaxValue || height > int.MaxValue) return;
        DrawImage(source.Resolve((int)width, (int)height), bounds);
    }

    private void Blend(nint sourceDc, NativeMethods.Rect destination, int sourceWidth, int sourceHeight, byte sourceConstantAlpha)
    {
        long wide = (long)destination.Right - destination.Left, high = (long)destination.Bottom - destination.Top;
        if (wide <= 0 || high <= 0 || wide > int.MaxValue || high > int.MaxValue) return;
        int width = (int)wide, height = (int)high;
        var blend = new NativeMethods.BlendFunction { Operation = 0, Flags = 0, SourceConstantAlpha = sourceConstantAlpha, AlphaFormat = 1 };
        if (!NativeMethods.AlphaBlend(deviceContext, destination.Left, destination.Top, width, height,
                sourceDc, 0, 0, sourceWidth, sourceHeight, blend))
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "AlphaBlend failed while drawing GDI content.");
    }

    private static bool Intersects(NativeMethods.Rect a, NativeMethods.Rect b) =>
        a.Right > a.Left && a.Bottom > a.Top && b.Right > b.Left && b.Bottom > b.Top &&
        a.Left < b.Right && b.Left < a.Right && a.Top < b.Bottom && b.Top < a.Bottom;

    private static byte Premultiply(byte channel, int alpha) => (byte)((channel * alpha + 127) / 255);

    internal sealed class CaptionRasterCache : IDisposable
    {
        private DecodedRasterImage? _source;
        private GdiAlphaSurface? _surface;
        private bool _hasAlpha;

        internal bool IsReleased => _surface is null || _surface.IsReleased;

        internal GdiAlphaSurface? Get(nint compatibleDc, DecodedRasterImage source, GdiRenderSession retirementOwner)
        {
            if (!ReferenceEquals(_source, source))
            {
                GdiAlphaSurface? previous = _surface;
                try { previous?.Dispose(); }
                finally
                {
                    if (previous?.IsReleased != false)
                    {
                        _surface = null;
                        _source = null;
                        _hasAlpha = false;
                    }
                }
                _source = source;
                ReadOnlySpan<byte> pixels = source.RgbaPixels;
                _hasAlpha = false;
                for (int i = 3; i < pixels.Length; i += 4)
                    if (pixels[i] != 0) { _hasAlpha = true; break; }
            }
            if (!_hasAlpha) return null;
            return _surface ??= GdiAlphaSurface.CreateImage(compatibleDc, source, retirementOwner);
        }

        public void Dispose()
        {
            try { _surface?.Dispose(); }
            finally
            {
                if (_surface?.IsReleased != false)
                {
                    _surface = null;
                    _source = null;
                    _hasAlpha = false;
                }
            }
        }
    }

    internal sealed partial class GdiAlphaSurface : IDisposable
    {
        private nint _dc, _bitmap, _original, _bits;
        private readonly GdiAlphaNativeOperations _native;
        private GdiAlphaSurface(nint dc, nint bitmap, nint original, nint bits, GdiAlphaNativeOperations native) =>
            (_dc, _bitmap, _original, _bits, _native) = (dc, bitmap, original, bits, native);
        internal nint DeviceContext => _dc;
        internal bool IsReleased => _dc == 0 && _bitmap == 0;

        internal static GdiAlphaSurface CreateImage(nint compatibleDc, DecodedRasterImage image, GdiRenderSession retirementOwner)
        {
            GdiAlphaNativeOperations native = retirementOwner.AlphaNative;
            nint dc = 0, bitmap = 0, original = 0, bits = 0;
            try
            {
                dc = native.CreateCompatibleDC(compatibleDc);
                if (dc == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreateCompatibleDC failed for an alpha image.");
                bitmap = native.CreateAlphaDibSection(compatibleDc, image.Width, image.Height, out bits);
                if (bitmap == 0 || bits == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreateDIBSection failed for an alpha image.");
                original = native.SelectObject(dc, bitmap);
                if (original == 0 || original == -1) throw new Win32Exception(Marshal.GetLastPInvokeError(), "SelectObject failed for an alpha image.");
                if (!native.GdiFlush()) throw new Win32Exception(Marshal.GetLastPInvokeError(), "GdiFlush failed before staging alpha image pixels.");
                ReadOnlySpan<byte> rgba = image.RgbaPixels;
                unsafe
                {
                    byte* destinationPixels = (byte*)bits;
                    fixed (byte* sourcePixels = rgba)
                    {
                        for (int i = 0; i < rgba.Length; i += 4)
                        {
                            int alpha = sourcePixels[i + 3];
                            destinationPixels[i] = Premultiply(sourcePixels[i + 2], alpha);
                            destinationPixels[i + 1] = Premultiply(sourcePixels[i + 1], alpha);
                            destinationPixels[i + 2] = Premultiply(sourcePixels[i], alpha);
                            destinationPixels[i + 3] = (byte)alpha;
                        }
                    }
                }
                return new GdiAlphaSurface(dc, bitmap, original, bits, native);
            }
            catch (Exception error)
            {
                var surface = new GdiAlphaSurface(dc, bitmap, original, bits, native);
                Exception? cleanupError = null;
                try { surface.Dispose(); }
                catch (Exception failure) { cleanupError = failure; }
                if (!surface.IsReleased) retirementOwner.RetainAlphaSurface(surface);
                if (cleanupError is not null) throw new AggregateException(error, cleanupError);
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
                throw;
            }
        }

        private static NativeMethods.BitmapInfo BitmapInfo(int width, int height) => new()
        {
            Header = new NativeMethods.BitmapInfoHeader
            {
                Size = (uint)Marshal.SizeOf<NativeMethods.BitmapInfoHeader>(), Width = width, Height = -height,
                Planes = 1, BitCount = 32, Compression = 0
            }
        };

        internal static nint CreateAlphaDibSection(nint compatibleDc, int width, int height, out nint bits)
        {
            NativeMethods.BitmapInfo info = BitmapInfo(width, height);
            return NativeMethods.CreateDIBSection(compatibleDc, in info, NativeMethods.DibRgbColors, out bits, 0, 0);
        }

        public void Dispose()
        {
            List<Exception>? failures = null;
            void RecordFailure(string message)
            {
                (failures ??= []).Add(new Win32Exception(Marshal.GetLastPInvokeError(), message));
            }

            if (_dc != 0 && _original != 0 && _original != -1)
            {
                if (_native.SelectObject(_dc, _original) is 0 or -1)
                    RecordFailure("SelectObject failed while restoring the original bitmap of an alpha surface.");
                else _original = 0;
            }
            if (_dc != 0)
            {
                if (!_native.DeleteDC(_dc)) RecordFailure("DeleteDC failed for an alpha surface.");
                else { _dc = 0; _original = 0; }
            }
            if (_bitmap != 0 && _dc == 0)
            {
                if (!_native.DeleteObject(_bitmap)) RecordFailure("DeleteObject failed for an alpha bitmap.");
                else _bitmap = 0;
            }
            if (failures is { Count: 1 }) throw failures[0];
            if (failures is { Count: > 1 }) throw new AggregateException("Releasing an alpha surface failed.", failures);
        }
    }
}
