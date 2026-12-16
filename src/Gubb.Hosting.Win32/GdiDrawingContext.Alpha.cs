using System.ComponentModel;
using System.Runtime.InteropServices;
using Gubb.Controls;
using Gubb.Platform.Win32;
using Gubb.Styling;

namespace Gubb.Hosting.Win32;

internal delegate nint CreateAlphaDibSectionOperation(nint compatibleDc, int width, int height, out nint bits);

internal sealed class GdiAlphaNativeOperations
{
    internal Func<nint, nint> CreateCompatibleDC { get; init; } = NativeMethods.CreateCompatibleDC;
    internal CreateAlphaDibSectionOperation CreateAlphaDibSection { get; init; } = GdiDrawingContext.GdiAlphaSurface.CreateAlphaDibSection;
    internal Func<nint, nint, nint> SelectObject { get; init; } = NativeMethods.SelectObject;
    internal Func<bool> GdiFlush { get; init; } = NativeMethods.GdiFlush;
    internal Func<nint, bool> DeleteDC { get; init; } = NativeMethods.DeleteDC;
    internal Func<nint, bool> DeleteObject { get; init; } = NativeMethods.DeleteObject;
}

internal sealed partial class GdiDrawingContext
{
    private GdiAlphaSurface? _solidAlphaSurface;

    public void FillRectangle(LogicalBounds bounds, RgbaColor colour)
    {
        VerifyDrawing();
        if (colour.A == 0 || _emptyClip || bounds.Width <= 0 || bounds.Height <= 0) return;
        if (colour.A == byte.MaxValue)
        {
            FillRectangle(bounds, new RgbColor(colour.R, colour.G, colour.B));
            return;
        }
        NativeMethods.Rect destination = ToLocalPixels(bounds);
        if (!Intersects(destination, _activeClip)) return;
        GdiAlphaSurface surface = GetSolidAlphaSurface(colour);
        Blend(surface.DeviceContext, destination, 1, 1, (byte)255);
    }

    private void BlendRoundedFill(NativeMethods.Rect bounds, int radiusPixels, RgbaColor colour)
    {
        GdiAlphaSurface surface = GetSolidAlphaSurface(colour);
        int saved = NativeMethods.SaveDC(deviceContext);
        if (saved == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "SaveDC failed before blending a rounded fill.");
        nint region = 0;
        Exception? failure = null;
        try
        {
            int ellipse = checked(radiusPixels * 2);
            region = radiusPixels == 0
                ? NativeMethods.CreateRectRgn(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom)
                : NativeMethods.CreateRoundRectRgn(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom, ellipse, ellipse);
            if (region == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not allocate the rounded-fill clip region.");
            int clipResult = NativeMethods.ExtSelectClipRgn(deviceContext, region, NativeMethods.RgnAnd);
            if (clipResult == 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "ExtSelectClipRgn failed for a rounded fill.");
            Blend(surface.DeviceContext, bounds, 1, 1, (byte)255);
        }
        finally
        {
            if (!NativeMethods.RestoreDC(deviceContext, saved))
                failure = new Win32Exception(Marshal.GetLastPInvokeError(), "RestoreDC failed after blending a rounded fill.");
            if (region != 0 && !NativeMethods.DeleteObject(region))
                failure ??= new Win32Exception(Marshal.GetLastPInvokeError(), "DeleteObject failed for a rounded-fill clip region.");
            if (failure is not null) throw failure;
        }
    }

    private GdiAlphaSurface GetSolidAlphaSurface(RgbaColor colour)
    {
        _solidAlphaSurface ??= GdiAlphaSurface.Create(deviceContext, [0, 0, 0, 0], _retirementOwner);
        _solidAlphaSurface.WriteSolid(colour.R, colour.G, colour.B, colour.A);
        return _solidAlphaSurface;
    }

    private void DisposeAlphaResources()
    {
        GdiAlphaSurface? surface = _solidAlphaSurface;
        if (surface is null) return;
        try { surface.Dispose(); }
        catch (Exception error)
        {
            _retirementOwner.RetainAlphaSurface(surface, error);
            _solidAlphaSurface = null;
        }
        finally { _solidAlphaSurface = null; }
    }

    internal sealed partial class GdiAlphaSurface
    {
        internal static GdiAlphaSurface Create(nint compatibleDc, byte[] pixels, GdiRenderSession retirementOwner)
        {
            GdiAlphaNativeOperations native = retirementOwner.AlphaNative;
            nint dc = 0, bitmap = 0, original = 0, bits = 0;
            try
            {
                dc = native.CreateCompatibleDC(compatibleDc);
                if (dc == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreateCompatibleDC failed for a solid alpha surface.");
                bitmap = native.CreateAlphaDibSection(compatibleDc, 1, 1, out bits);
                if (bitmap == 0 || bits == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreateDIBSection failed for a solid alpha surface.");
                original = native.SelectObject(dc, bitmap);
                if (original == 0 || original == -1) throw new Win32Exception(Marshal.GetLastPInvokeError(), "SelectObject failed for a solid alpha surface.");
                if (!native.GdiFlush()) throw new Win32Exception(Marshal.GetLastPInvokeError(), "GdiFlush failed before staging solid alpha pixels.");
                Marshal.Copy(pixels, 0, bits, pixels.Length);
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

        internal void WriteSolid(byte red, byte green, byte blue, byte alpha)
        {
            if (!_native.GdiFlush()) throw new Win32Exception(Marshal.GetLastPInvokeError(), "GdiFlush failed before updating a solid alpha pixel.");
            Marshal.WriteByte(_bits, 0, Premultiply(blue, alpha));
            Marshal.WriteByte(_bits, 1, Premultiply(green, alpha));
            Marshal.WriteByte(_bits, 2, Premultiply(red, alpha));
            Marshal.WriteByte(_bits, 3, alpha);
        }
    }
}
